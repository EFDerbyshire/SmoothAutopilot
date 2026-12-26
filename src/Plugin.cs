using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using NuclearOption.MissionEditorScripts;
using UnityEngine;

namespace SmoothAutopilot;

[BepInPlugin("shire.smoothautopilot", "Smooth Autopilot", "0.12.0")]
[BepInDependency(OldAutopilot.Id, BepInDependency.DependencyFlags.SoftDependency)]
public class Plugin : BaseUnityPlugin
{
	internal static ManualLogSource Log;
	private static ConfigEntry<KeyCode> toggleKey, panelKey, holdKey, throttleKey, terrainKey, guardKey, formationKey, leftKey, rightKey, higherKey, lowerKey, fasterKey, slowerKey, nozzleKey;
	internal static ConfigEntry<TurnDirection> HoldTurns;
	internal static ConfigEntry<TurnDirection> FormationSide;
	internal static ConfigEntry<FormationShape> Shape;
	internal static ConfigEntry<CarrierLanding> Recovery;
	internal static ConfigEntry<bool> Guard;
	internal static ConfigEntry<float> HoldMinutes, TerrainHeight, Spacing, DescentAngle, MaxClimb, MaxDescent, MaxBank, MaxThrottle, StickLimit;
	private float heldSince, nextRepeat;

	private void Awake()
	{
		Log = Logger;
		toggleKey = Config.Bind("Keys", "On or off", KeyCode.Insert, "Holds the altitude, heading and speed you have now, or follows your route if the map has one.");
		panelKey = Config.Bind("Keys", "Panel", KeyCode.F5, "Opens or closes the window where you can type the settings.");
		holdKey = Config.Bind("Keys", "Hold", KeyCode.Period, "Flies a racetrack where you are, or at the mouse pointer when the big map is open. Press again to leave it.");
		throttleKey = Config.Bind("Keys", "Autothrottle", KeyCode.Minus, "Holds the speed you have now while you fly by hand. With the autopilot on, switches its speed hold on or off.");
		terrainKey = Config.Bind("Keys", "Terrain following", KeyCode.K, "Follows the ground at the height set below, or goes back to holding the altitude.");
		guardKey = Config.Bind("Keys", "GCAS", KeyCode.None, "Switches the ground collision avoidance on or off.");
		formationKey = Config.Bind("Keys", "Formation", KeyCode.J, "Flies in formation with the friendly aircraft selected on the map, or with the nearest one. Press again to leave.");
		leftKey = Config.Bind("Keys", "Heading left", KeyCode.LeftArrow, "Leaves the route. In a hold, changes the inbound heading.");
		rightKey = Config.Bind("Keys", "Heading right", KeyCode.RightArrow, "Leaves the route. In a hold, changes the inbound heading.");
		// 0.1.0 saved numpad keys as "Altitude up" and so on, which would win over new defaults under the same names.
		higherKey = Config.Bind("Keys", "Climb", KeyCode.RightBracket, "Hold to change it faster.");
		lowerKey = Config.Bind("Keys", "Descend", KeyCode.LeftBracket, "Hold to change it faster.");
		fasterKey = Config.Bind("Keys", "Faster", KeyCode.UpArrow, "Also takes the throttle back after you moved it.");
		slowerKey = Config.Bind("Keys", "Slower", KeyCode.DownArrow, "Also takes the throttle back after you moved it.");
		nozzleKey = Config.Bind("Keys", "Nozzles by hand", KeyCode.LeftAlt, "Hold this and press Faster or Slower to turn the nozzles forward or down, instead of changing the speed.");
		HoldTurns = Config.Bind("Hold", "Turns", TurnDirection.Right, "Takes effect at once, also during a hold.");
		HoldMinutes = Config.Bind("Hold", "Leg minutes", 1f, new ConfigDescription("Length of the straight legs. Takes effect at once, also during a hold.", new AcceptableValueRange<float>(0.5f, 10f)));
		Shape = Config.Bind("Formation", "Shape", FormationShape.Wedge, "Wedge is beside and behind the leader, Column behind, Line beside. Takes effect at once.");
		FormationSide = Config.Bind("Formation", "Side", TurnDirection.Right, "Your side of the leader in a wedge or line. Takes effect at once.");
		Spacing = Config.Bind("Formation", "Spacing", 150f, new ConfigDescription("Metres.", new AcceptableValueRange<float>(50f, 2000f)));
		Recovery = Config.Bind("Autoland", "Carrier landing", CarrierLanding.CaseIII, "CaseIII comes straight in from far behind. CaseI flies past the carrier, turns back beside it and lands out of a tight left turn. Takes effect at the next landing.");
		Guard = Config.Bind("Terrain", "GCAS", true, "Pulls up when you are about to fly into the ground, also while you fly by hand. Off while the landing gear is down.");
		TerrainHeight = Config.Bind("Terrain", "Terrain following height", 100f, new ConfigDescription("Metres above the ground. Below 30 only counts over the sea.", new AcceptableValueRange<float>(9f, 1000f)));
		MaxClimb = Config.Bind("Limits", "Steepest climb", 10f, new ConfigDescription("Degrees.", new AcceptableValueRange<float>(1f, 45f)));
		MaxDescent = Config.Bind("Limits", "Steepest descent", 10f, new ConfigDescription("Degrees.", new AcceptableValueRange<float>(1f, 45f)));
		DescentAngle = Config.Bind("Limits", "Descent to waypoints", 5f, new ConfigDescription("Degrees. How steeply it descends to a waypoint with an altitude.", new AcceptableValueRange<float>(1f, 20f)));
		MaxBank = Config.Bind("Limits", "Steepest bank", 30f, new ConfigDescription("Degrees. Lower for aircraft with a low G limit.", new AcceptableValueRange<float>(5f, 60f)));
		MaxThrottle = Config.Bind("Limits", "Highest throttle", 0.89f, new ConfigDescription("1 also allows the afterburner, and a ship's flank speed.", new AcceptableValueRange<float>(0.1f, 1f)));
		StickLimit = Config.Bind("Limits", "Stick movement that switches it off", 0.25f, new ConfigDescription("1 is full stick.", new AcceptableValueRange<float>(0.05f, 1f)));
		new Harmony("shire.smoothautopilot").PatchAll(typeof(Plugin).Assembly);
	}

	private void Update()
	{
		RouteMap.CheckOwner();
		Flight.CheckPilot();
		Panel.Update();
		if (GameplayUI.GameIsPaused || InputFieldChecker.InsideInputField || CursorManager.GetFlag(CursorFlags.Chat)) return;
		if (Input.GetKeyDown(panelKey.Value)) Panel.Toggle();
		if (Input.GetKeyDown(toggleKey.Value)) Flight.Toggle();
		if (Input.GetKeyDown(holdKey.Value))
		{
			if (DynamicMap.mapMaximized) RouteMap.HoldAtCursor();
			else Flight.ToggleHold();
		}
		if (Input.GetKeyDown(throttleKey.Value)) Flight.ToggleSpeed();
		if (Input.GetKeyDown(terrainKey.Value)) Flight.ToggleTerrain();
		if (Input.GetKeyDown(formationKey.Value)) Flight.ToggleFormation();
		if (Input.GetKeyDown(guardKey.Value))
		{
			Guard.Value = !Guard.Value;
			Say(Guard.Value ? "GCAS <b>on</b>" : "GCAS <b>off</b>");
		}
		if (!Flight.On && !Flight.AutoThrottle) return;
		if (!Input.GetKey(nozzleKey.Value)) Flight.NudgeSpeed(Held(fasterKey) - Held(slowerKey));
		if (!Flight.On) return;
		Flight.NudgeHeading(Held(rightKey) - Held(leftKey));
		Flight.NudgeAltitude(Held(higherKey) - Held(lowerKey));
	}

	// Steps to take this frame: one on the press, then repeats that speed up while the key stays down.
	private int Held(ConfigEntry<KeyCode> key)
	{
		if (Input.GetKeyDown(key.Value))
		{
			heldSince = Time.unscaledTime;
			nextRepeat = heldSince + 0.35f;
			return 1;
		}
		if (!Input.GetKey(key.Value) || Time.unscaledTime < nextRepeat) return 0;
		nextRepeat = Time.unscaledTime + 0.1f;
		return Time.unscaledTime - heldSince > 2f ? 5 : 1;
	}

	private void OnGUI()
	{
		Panel.Draw();
		if (!Flight.On && !Flight.AutoThrottle && !Flight.Guarding || GameplayUI.UIHidden || Event.current.type != EventType.Repaint) return;
		var style = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.UpperCenter, fontSize = Mathf.Max(12, Screen.height / 65) };
		GUI.color = Color.green;
		GUI.Label(new Rect(0f, Screen.height * 0.1f, Screen.width, 40f), Flight.Status, style);
		GUI.color = Color.white;
	}

	// +1 turns the nozzles forward, -1 down.
	internal static int NozzleKeys => !Input.GetKey(nozzleKey.Value) ? 0 : (Input.GetKey(fasterKey.Value) ? 1 : 0) - (Input.GetKey(slowerKey.Value) ? 1 : 0);

	internal static bool SpeedKeyDown => Input.GetKey(fasterKey.Value) || Input.GetKey(slowerKey.Value);

	internal static void Say(string message) => SceneSingleton<AircraftActionsReport>.i?.ReportText(message, 4f);
}

internal enum TurnDirection { Right, Left }
internal enum CarrierLanding { CaseIII, CaseI }

// The state of the autopilot for the local player's vehicle.
internal static class Flight
{
	internal static bool On { get; private set; }
	internal static bool SpeedOn { get; private set; }
	// Only the throttle: the player steers.
	internal static bool AutoThrottle => SpeedOn && !On;
	private static Aircraft aircraft;
	private static bool ship, onRoute;
	private static float track;
	private static float pilotPitch, pilotRoll, pilotYaw, pilotThrottle;
	private static float shipYaw = 0.02f, accel, dryAccel;
	private static readonly PlaneLaw plane = new();
	internal static readonly VerticalLaw Vertical = new();
	private static readonly SpeedLaw throttle = new();
	private static readonly TerrainLaw terrain = new();
	private static readonly GuardLaw guard = new();
	// What the autopilot steers. The player keeps the rest.
	internal static bool AltitudeOn { get; private set; }
	internal static bool HeadingOn { get; private set; }

	internal static float Altitude;
	// Metres a second, or a Mach number while UseMach.
	private static float speed;
	private static bool useMach;
	// With two speeds, `speed` is for cruise and this one for altitude changes.
	private static float climbSpeed;
	private static bool twoSpeeds;
	private static Aircraft speedsFor;

	internal static bool Climbing { get; private set; }

	private static bool UseClimbSpeed => twoSpeeds && Climbing && !ship;

	internal static bool TwoSpeeds
	{
		get => twoSpeeds;
		set
		{
			// Goes on with the speed it flies now.
			if (value) climbSpeed = speed;
			else if (UseClimbSpeed) speed = climbSpeed;
			twoSpeeds = value;
		}
	}

	internal static bool IsShipNow => ship;

	private static float SpeedOfSound => aircraft == null ? 340f : LevelInfo.GetSpeedOfSound(aircraft.transform.position.GlobalY());

	internal static float TargetSpeed
	{
		get => GetSpeed(UseClimbSpeed, false);
		set => SetSpeed(UseClimbSpeed, false, value);
	}

	// In metres a second or as a Mach number.
	internal static float GetSpeed(bool climb, bool mach)
	{
		float value = climb ? climbSpeed : speed;
		return mach == useMach ? value : mach ? value / SpeedOfSound : value * SpeedOfSound;
	}

	internal static void SetSpeed(bool climb, bool mach, float value)
	{
		value = Mathf.Max(mach == useMach ? value : mach ? value * SpeedOfSound : value / SpeedOfSound, 0f);
		if (climb) climbSpeed = value;
		else speed = value;
		TakeThrottle();
		// On the way to the approach, this changes how fast it flies there.
		if (OnRunway && BeforeApproach) Autoland.Landing.FarSpeed = TargetSpeed;
	}

	internal static bool UseMach
	{
		get => useMach;
		set
		{
			float factor = value == useMach ? 1f : value ? 1f / SpeedOfSound : SpeedOfSound;
			speed *= factor;
			climbSpeed *= factor;
			useMach = value;
		}
	}

	// The heading to fly, or a hold's inbound heading.
	internal static float Heading
	{
		get => RouteMap.Hold != null ? RouteMap.Hold.Inbound : track;
		set
		{
			if (RouteMap.Hold != null)
			{
				RouteMap.Hold.Inbound = value;
				return;
			}
			CancelTask();
			onRoute = false;
			track = value;
			TakeHeading();
		}
	}

	internal static float Track => track;

	internal static bool CanHover => On && !ship && aircraft != null && Nozzles.CanHover(aircraft);
	private static bool Rotary => On && !ship && aircraft != null && Helicopter.Is(aircraft);
	internal static bool HasNozzles => On && !ship && aircraft != null && Nozzles.Has(aircraft);

	internal static bool OnRunway => On && Autoland.On;
	internal static bool OnCarrier => OnRunway && Autoland.Landing.Hook;
	internal static bool OnPad => On && PadLanding.On;
	internal static bool Landing => OnRunway || OnPad;
	// Still on the way there, at a speed the player can choose.
	internal static bool BeforeApproach => OnPad ? PadLanding.Law.Phase == PadPhase.Transit : OnRunway && Autoland.Landing.Early;

	// Whether waypoints decide the altitude and speed, where they have one.
	private static bool vnav = true;
	internal static bool Vnav
	{
		get => vnav;
		set
		{
			vnav = value;
			if (value && On && !Landing && !InFormation && Vertical.Mode != VerticalMode.Terrain) Vertical.Select(VerticalMode.Altitude, Read(aircraft));
		}
	}

	// The next waypoint with an altitude, or with a speed, and the way to go to it.
	private static Waypoint Next(System.Func<Waypoint, float> value, out float distance)
	{
		distance = 0f;
		var here = aircraft.GlobalPosition();
		var from = new Vector2(here.x, here.z);
		foreach (var point in RouteMap.Points)
		{
			var to = new Vector2(point.x, point.z);
			distance += Vector2.Distance(from, to);
			from = to;
			if (value(point) > 0f) return point;
		}
		return null;
	}

	private static bool descending;

	// Sets the altitude and speed for the waypoints ahead.
	private static void PlanRoute(in FlightState now)
	{
		descending = false;
		if (ship || !Vnav || !onRoute || !HeadingOn) return;
		if (Next(p => p.Speed, out float left) is { } fast && SpeedOn && Profile.SlowDown(now.Speed, fast.Speed, left))
			speed = climbSpeed = useMach ? fast.Speed / SpeedOfSound : fast.Speed;
		if (!AltitudeOn || Vertical.Mode == VerticalMode.Terrain || Next(p => p.Altitude, out left) is not { } high) return;
		float angle = Plugin.DescentAngle.Value * Mathf.Deg2Rad;
		if (Altitude != high.Altitude && Profile.Start(now, high.Altitude, left, angle)) Altitude = high.Altitude;
		descending = Altitude == high.Altitude && now.Altitude > Altitude + 3f;
		descent = descending ? Profile.Descend(now, Altitude, left, angle, 1.6f * now.Speed * Mathf.Sin(angle)) : 0f;
	}

	private static float descent;

	internal static bool InFormation => On && Wingman.On;

	internal static bool Navigating => On && HeadingOn && !Landing && !InFormation && (onRoute || RouteMap.Holding);

	internal static void Toggle()
	{
		if (On) Disengage("Autopilot <b>off</b>");
		else Engage();
	}

	internal static void Select(VerticalMode mode)
	{
		CancelTask();
		Vnav &= mode == VerticalMode.Terrain;
		var now = Read(aircraft);
		if (Vertical.Mode == VerticalMode.Terrain && mode == VerticalMode.Altitude) Altitude = now.Altitude;
		TakeAltitude();
		Vertical.Select(mode, now);
		if (mode != VerticalMode.Terrain) return;
		terrain.Reset(now);
		nextPlan = 0f;
		past = null;
	}

	internal static void ToggleTerrain()
	{
		if (!On) Engage();
		if (!On) return;
		if (ship) Plugin.Say("Ships can't follow terrain");
		else Select(Vertical.Mode == VerticalMode.Terrain ? VerticalMode.Altitude : VerticalMode.Terrain);
	}

	private static void TakeAltitude()
	{
		if (!On || AltitudeOn || !aircraft.TryGetPilotPlayerState(out var state)) return;
		AltitudeOn = true;
		pilotPitch = state.pitchInput;
		plane.Reset(Read(aircraft));
	}

	private static void TakeHeading()
	{
		if (!On || HeadingOn || !aircraft.TryGetPilotPlayerState(out var state)) return;
		HeadingOn = true;
		pilotRoll = state.rollInput;
		pilotYaw = state.yawInput;
		plane.Reset(Read(aircraft));
	}

	internal static void ToggleAltitude()
	{
		if (!On || ship || Landing || InFormation) return;
		if (!AltitudeOn)
		{
			Altitude = Read(aircraft).Altitude;
			TakeAltitude();
			return;
		}
		if (NeedsAll()) return;
		AltitudeOn = false;
		Vertical.Select(VerticalMode.Altitude, Read(aircraft));
		if (!HeadingOn) OnlyThrottle();
	}

	internal static void ToggleHeading()
	{
		if (!On || ship || Landing || InFormation) return;
		if (!HeadingOn)
		{
			track = Read(aircraft).Track;
			TakeHeading();
			return;
		}
		if (NeedsAll()) return;
		HeadingOn = false;
		if (!AltitudeOn) OnlyThrottle();
	}

	// A helicopter's controls all depend on each other.
	private static bool NeedsAll()
	{
		if (Rotary) Plugin.Say("In this aircraft, the autopilot needs all the controls");
		return Rotary;
	}

	// Without both holds, all that can be left is the autothrottle.
	private static void OnlyThrottle()
	{
		if (!SpeedOn) Disengage("Autopilot <b>off</b>");
		else
		{
			On = false;
			Plugin.Say("Autopilot <b>off</b>, autothrottle stays on");
		}
	}

	// Lands on the nearest runway, or on the next nearest one.
	internal static void Land(bool next = false)
	{
		if (!On) Engage();
		if (!On) return;
		string problem = ship ? "Ships can't land" : Rotary ? "This aircraft lands with VERTICAL" : Nozzles.Flying ? "Too slow for a normal landing: fly faster first" : Autoland.Start(aircraft, LandingBank, next);
		if (problem != null)
		{
			Plugin.Say(problem);
			return;
		}
		PadLanding.Stop();
		Wingman.Stop();
		RouteMap.Hold = null;
		onRoute = false;
		TakeAltitude();
		TakeHeading();
		TakeThrottle();
		Climbing = false;
		TargetSpeed = Mathf.Max(Autoland.Landing.FarSpeed, TargetSpeed);
		Plugin.Say($"Autoland: {Autoland.Name}");
	}

	// Starts the way to the same carrier over.
	internal static void Recover(CarrierLanding way)
	{
		if (Plugin.Recovery.Value == way || !OnCarrier || !BeforeApproach) return;
		Plugin.Recovery.Value = way;
		Autoland.Begin(LandingBank);
		Autoland.Landing.FarSpeed = TargetSpeed;
	}

	// Lands straight down on the nearest helipad or runway, or on the next nearest one.
	internal static void LandVertically(bool next = false)
	{
		if (!On) Engage();
		if (!On) return;
		string problem = ship ? "Ships can't land" : PadLanding.Start(aircraft, LandingBank, next);
		if (problem != null)
		{
			Plugin.Say(problem);
			return;
		}
		Autoland.Stop();
		Wingman.Stop();
		brake = 0f;
		RouteMap.Hold = null;
		onRoute = false;
		TakeAltitude();
		TakeHeading();
		TakeThrottle();
		Nozzles.ByHand = false;
		Climbing = false;
		// Switched on in a hover: don't creep all the way there.
		if (TargetSpeed < 1.2f * Nozzles.FlyingSpeed(aircraft)) TargetSpeed = 1.8f * Nozzles.FlyingSpeed(aircraft);
		Plugin.Say($"Vertical landing: {PadLanding.Name}");
	}

	internal static void ToggleFormation()
	{
		if (InFormation) CancelTask();
		else Join();
	}

	internal static void Join(bool next = false)
	{
		if (!On) Engage();
		if (!On) return;
		string problem = ship ? "Ships can't fly in formation" : Wingman.Join(aircraft, next);
		if (problem != null)
		{
			Plugin.Say(problem);
			return;
		}
		Autoland.Stop();
		PadLanding.Stop();
		brake = 0f;
		RouteMap.Hold = null;
		onRoute = false;
		TakeAltitude();
		TakeHeading();
		TakeThrottle();
		Wingman.Law.Reset(Read(aircraft));
		Plugin.Say($"Formation: following {Wingman.Name}");
	}

	// Ends a landing or a formation, and goes back to holding altitude, heading and speed.
	internal static void CancelTask(bool say = true)
	{
		if (InFormation)
		{
			Wingman.Stop();
			var here = Read(aircraft);
			Altitude = here.Altitude;
			track = here.Track;
			if (!twoSpeeds) TargetSpeed = here.Speed;
			plane.Reset(here);
			Vertical.Select(VerticalMode.Altitude, here);
			if (say) Plugin.Say("Formation <b>off</b>, holding altitude and heading");
			return;
		}
		if (!Landing) return;
		var now = Read(aircraft);
		bool vertical = OnPad;
		Altitude = Mathf.Max(now.Altitude, vertical ? PadLanding.SafeAltitude : Autoland.SafeAltitude);
		track = now.Track;
		if (!twoSpeeds || vertical) TargetSpeed = vertical ? now.Speed : Autoland.Landing.PatternSpeed;
		Autoland.Stop();
		PadLanding.Stop();
		brake = 0f;
		plane.Reset(now);
		Vertical.Select(VerticalMode.Altitude, now);
		if (say) Plugin.Say((vertical ? "Vertical landing" : "Autoland") + " <b>off</b>, holding altitude and heading");
	}

	internal static void ToggleSpeed()
	{
		if (Landing || InFormation) Plugin.Say(Landing ? "Autoland needs the throttle" : "The formation needs the throttle");
		else if (!On && !SpeedOn) EngageThrottle();
		else if (NeedsAll()) return;
		else if (AutoThrottle) Disengage("Autothrottle <b>off</b>");
		else if (!SpeedOn) TakeThrottle();
		else if (aircraft.TryGetPilotPlayerState(out var state)) GiveThrottleBack(state);
	}

	internal static void ToggleNav()
	{
		if (Navigating)
		{
			RouteMap.Hold = null;
			onRoute = false;
			track = Read(aircraft).Track;
		}
		else if (RouteMap.Points.Count > 0 || RouteMap.Holding) FollowRoute();
		else Plugin.Say("No route yet: right-click on the big map to add waypoints");
	}

	private static string VerticalStatus
	{
		get
		{
			if (!AltitudeOn) return "ALT manual   ";
			string to = UnitConverter.AltitudeReading(Altitude);
			return Vertical.Mode switch
			{
				VerticalMode.VerticalSpeed => $"V/S {UnitConverter.ClimbRateReading(Vertical.ClimbRate)}, ALT SEL {to}   ",
				VerticalMode.Pitch => $"PITCH {Vertical.Pitch * Mathf.Rad2Deg:F1}°, ALT SEL {to}   ",
				VerticalMode.LevelChange => $"FLCH {to}   ",
				VerticalMode.Terrain => $"TERR {UnitConverter.AltitudeReading(Plugin.TerrainHeight.Value)}   ",
				_ => $"ALT {to}   ",
			};
		}
	}

	internal static string Status
	{
		get
		{
			if (Guarding) return "GCAS   PULLING UP";
			string cruise = BeforeApproach ? "   " + SpeedStatus("SPD") : "";
			if (OnRunway) return "AUTOPILOT   " + Autoland.Status + cruise;
			string hanging = Nozzles.Flying && !Rotary ? $"   NOZ {Nozzles.Angle:F0}°" : "";
			if (OnPad) return "AUTOPILOT   " + PadLanding.Status + cruise + hanging;
			if (InFormation) return "AUTOPILOT   " + Wingman.Status + hanging;
			if (!On) return "AUTOTHROTTLE   " + SpeedStatus("SPD");
			string heading = $"HDG {Mathf.Repeat(Mathf.Round(track * Mathf.Rad2Deg), 360f):000}";
			if (RouteMap.Hold != null) heading = RouteMap.HoldText;
			if (onRoute && !RouteMap.Holding) heading += $" ({RouteMap.Points.Count} to go{(Vnav && !ship && RouteMap.Points.Any(p => p.Altitude > 0f || p.Speed > 0f) ? ", VNAV" : "")})";
			if (!HeadingOn) heading = "HDG manual";
			string line = "AUTOPILOT   " + (ship ? "" : VerticalStatus) + heading;
			string label = !twoSpeeds || ship ? "SPD" : Climbing ? "CLB" : "CRZ";
			return line + "   " + (SpeedOn ? SpeedStatus(label) : "SPD manual") + hanging;
		}
	}

	private static string SpeedStatus(string label) => useMach ? $"{label} M{GetSpeed(UseClimbSpeed, true):F2}" : $"{label} {UnitConverter.SpeedReading(TargetSpeed)}";

	private static void EngageThrottle()
	{
		if (!GameManager.GetLocalAircraft(out var a) || a.disabled || !a.TryGetPilotPlayerState(out var state) || a.pilots[0].currentState != state) return;
		string problem = IsShip(a) || a.pilots[0].pilotType is Pilot.PilotType.Helo or Pilot.PilotType.Tiltwing ? "The autothrottle only works in planes"
			: a.IsAutoHoverEnabled() ? "Switch auto hover off first" : a.radarAlt < 2f ? "Too low for the autothrottle" : null;
		if (problem != null)
		{
			Plugin.Say(problem);
			return;
		}
		aircraft = a;
		ship = false;
		Measure(aircraft);
		// The two speeds belong to the autopilot's altitude changes.
		twoSpeeds = Climbing = false;
		speed = climbSpeed = useMach ? a.speed / SpeedOfSound : a.speed;
		speedsFor = a;
		OldAutopilot.ReleaseThrottle();
		TakeThrottle();
		Plugin.Say("Autothrottle <b>on</b>");
	}

	// Runs each physics step while the player steers.
	private static void HoldSpeed(PilotPlayerState state)
	{
		if (aircraft == null || state.pilot.aircraft != aircraft || aircraft.disabled) Disengage(null);
		else if (aircraft.radarAlt < 2f || aircraft.IsAutoHoverEnabled()) Disengage("Autothrottle <b>off</b>");
		else if (Mathf.Abs(state.simulatedThrottle - pilotThrottle) > 0.1f || OldAutopilot.HasThrottle)
		{
			// The lever already holds the new position, so don't write over it.
			SpeedOn = false;
			aircraft = null;
			Plugin.Say("Autothrottle <b>off</b>: speed is manual");
		}
		else
		{
			throttle.Approach(aircraft.speed, TargetSpeed, dryAccel, Plugin.MaxThrottle.Value, Time.fixedDeltaTime, 10f);
			aircraft.GetInputs().throttle = throttle.Throttle;
		}
	}

	internal static void Engage()
	{
		if (!GameManager.GetLocalAircraft(out var a) || a.disabled || !a.TryGetPilotPlayerState(out var state) || a.pilots[0].currentState != state) return;
		string problem = Problem(a);
		if (problem != null)
		{
			Plugin.Say(problem);
			return;
		}

		aircraft = a;
		ship = IsShip(a);
		Measure(aircraft);
		var now = Read(aircraft);
		if (ship) track = now.Track;
		else
		{
			// Aim for where it can level off and roll out, so that it doesn't come back.
			Altitude = now.Altitude + now.ClimbRate * Mathf.Abs(now.ClimbRate) / 5f;
			track = now.Track + Laws.G * Mathf.Tan(Mathf.Clamp(now.Bank, -1f, 1f)) / Mathf.Max(now.Speed, 20f) * 1.5f;
		}
		// Hovering: stay here instead of creeping away.
		if (Nozzles.CanHover(a) && Flat(a.rb.linearVelocity).magnitude < 3f) now.Speed = 0f;
		onRoute = RouteMap.Points.Count > 0;
		plane.Reset(now);
		Vertical.Select(VerticalMode.Altitude, now);
		pilotPitch = state.pitchInput;
		pilotRoll = state.rollInput;
		pilotYaw = state.yawInput;
		Climbing = false;
		// Two speeds are a plan for the whole flight, so they stay.
		if (!AutoThrottle && (!twoSpeeds || speedsFor != a)) speed = climbSpeed = useMach ? now.Speed / SpeedOfSound : now.Speed;
		speedsFor = a;
		TakeThrottle();
		On = AltitudeOn = HeadingOn = true;
		Nozzles.ByHand = false;
		OldAutopilot.SwitchOff();
		Plugin.Say(RouteMap.Holding ? "Autopilot <b>on</b>, back to your hold" : onRoute ? "Autopilot <b>on</b>, following your route" : "Autopilot <b>on</b>");
	}

	internal static void ToggleHold()
	{
		if (!On) return;
		if (RouteMap.Holding)
		{
			RouteMap.Hold = null;
			onRoute = RouteMap.Points.Count > 0;
			track = Read(aircraft).Track;
			Plugin.Say(onRoute ? "Autopilot: leaving the hold, following your route" : "Autopilot: leaving the hold");
			return;
		}
		CancelTask(false);
		TakeHeading();
		if (!onRoute) RouteMap.Points.Clear();
		RouteMap.HoldAt(aircraft.GlobalPosition(), Read(aircraft).Track);
	}

	// Turn radius and leg length for the current speed.
	internal static (float radius, float leg) HoldSize(Aircraft a)
	{
		float speed = Mathf.Max(a.speed, IsShip(a) ? 1f : 20f), leg = speed * 60f * Plugin.HoldMinutes.Value;
		return IsShip(a) ? (ShipLaw.TurnRadius(speed, shipYaw), leg) : (speed * speed / (Laws.G * Mathf.Tan(Hold.TurnBank(speed, BankLimit(a)))), leg);
	}

	// A 60 degree bank already takes 2 G: leave room below the airframe's limit.
	private static float BankLimit(Aircraft a) => Helicopter.Is(a) ? Mathf.Min(Plugin.MaxBank.Value, Helicopter.Tilts ? 15f : 20f) * Mathf.Deg2Rad : Mathf.Min(Mathf.Min(Plugin.MaxBank.Value, 60f) * Mathf.Deg2Rad, Mathf.Acos(1f / Mathf.Max(0.6f * a.GetControlsFilter().flyByWire.gLimitPositive, 1.1f)));

	private static string Problem(Aircraft a)
	{
		if (IsShip(a)) return null;
		if (!Helicopter.Is(a) && !a.GetControlsFilter().flyByWire.Enabled) return "The autopilot can't fly this aircraft: it has no fly-by-wire";
		if (a.IsAutoHoverEnabled()) return "Switch auto hover off first";
		if (a.radarAlt < (Nozzles.CanHover(a) ? 5f : 20f)) return "Too low for the autopilot";
		return !Nozzles.CanHover(a) && a.speed < 0.8f * a.GetAircraftParameters().landingSpeed ? "Too slow for the autopilot" : null;
	}

	// By name, so that the mod also works without BOTE. BOTE puts this script on every ship the player can steer.
	internal static bool IsShip(Aircraft a) => a.GetComponent("ShipPartBridge") != null;

	internal static void Disengage(string message)
	{
		if (!On && !SpeedOn) return;
		if (aircraft != null && aircraft.TryGetPilotPlayerState(out var state)) GiveThrottleBack(state);
		On = SpeedOn = false;
		Nozzles.Stop();
		Autoland.Stop();
		PadLanding.Stop();
		Wingman.Stop();
		brake = 0f;
		aircraft = null;
		if (message != null) Plugin.Say(message);
	}

	// Steer stops being called when the player ejects, dies or hands over to an automatic landing.
	internal static void CheckPilot()
	{
		if ((On || SpeedOn) && (aircraft == null || aircraft.disabled || aircraft.pilots[0].currentState is not PilotPlayerState)) Disengage(null);
	}

	private static void TakeThrottle()
	{
		if (SpeedOn || aircraft == null || !aircraft.TryGetPilotPlayerState(out var state)) return;
		SpeedOn = true;
		pilotThrottle = state.simulatedThrottle;
		throttle.Reset(aircraft.speed, aircraft.GetInputs().throttle);
	}

	// The game keeps the pilot's own throttle in this field. Without this, it would jump back to where it was before the autopilot.
	private static void GiveThrottleBack(PilotPlayerState state)
	{
		if (!SpeedOn) return;
		SpeedOn = false;
		float value = throttle.Throttle;
		if (state.collective && PlayerSettings.invertCollective) value = 1f - value;
		state.simulatedThrottle = PlayerSettings.throttleUseNegative ? 2f * value - 1f : value;
	}

	internal static void NudgeHeading(int steps)
	{
		if (steps == 0) return;
		Heading = (Mathf.Round(Heading * Mathf.Rad2Deg) + steps) * Mathf.Deg2Rad;
	}

	internal static void NudgeAltitude(int steps)
	{
		if (steps == 0 || ship) return;
		if (Vertical.Mode == VerticalMode.Terrain && AltitudeOn && !Landing && !InFormation)
		{
			float step = PlayerSettings.unitSystem == PlayerSettings.UnitSystem.Metric ? 10f : 50f / 3.28084f;
			Plugin.TerrainHeight.Value = (Mathf.Round(Plugin.TerrainHeight.Value / step) + steps) * step;
			return;
		}
		CancelTask();
		TakeAltitude();
		if (Navigating) Vnav = false;
		float unit = PlayerSettings.unitSystem == PlayerSettings.UnitSystem.Metric ? 50f : 100f / 3.28084f;
		Altitude = Mathf.Max((Mathf.Round(Altitude / unit) + steps) * unit, unit);
	}

	internal static void NudgeSpeed(int steps)
	{
		if (steps == 0 || InFormation || Landing && !BeforeApproach) return;
		if (Navigating) Vnav = false;
		SetTarget(steps);
	}

	private static void SetTarget(int steps)
	{
		if (useMach)
		{
			SetSpeed(UseClimbSpeed, true, (Mathf.Round(GetSpeed(UseClimbSpeed, true) * 100f) + steps) / 100f);
			return;
		}
		float unit = (ship ? 1f : 10f) * (PlayerSettings.unitSystem == PlayerSettings.UnitSystem.Metric ? 1f / 3.6f : 1f / 1.94384f);
		TargetSpeed = (Mathf.Round(TargetSpeed / unit) + steps) * unit;
	}

	internal static void FollowRoute()
	{
		CancelTask(false);
		TakeHeading();
		onRoute = RouteMap.Points.Count > 0;
	}

	private static FlightState Read(Aircraft aircraft)
	{
		bool ship = Flight.ship && aircraft == Flight.aircraft;
		var body = aircraft.cockpit.xform;
		var spin = body.InverseTransformDirection(aircraft.CockpitRB().angularVelocity);
		Vector3 velocity = aircraft.rb.linearVelocity, along = ship || velocity.x * velocity.x + velocity.z * velocity.z < 64f ? aircraft.transform.forward : velocity;
		return new FlightState
		{
			Speed = ship ? Vector3.Dot(velocity, along) : aircraft.speed,
			Altitude = aircraft.transform.position.GlobalY(),
			ClimbRate = velocity.y,
			Pitch = Mathf.Asin(Mathf.Clamp(body.forward.y, -1f, 1f)),
			Bank = Mathf.Atan2(-body.right.y, body.up.y),
			PitchRate = -spin.x,
			RollRate = -spin.z,
			YawRate = spin.y,
			Track = Mathf.Atan2(along.x, along.z),
		};
	}

	// How strongly this vehicle accelerates, and for a ship also how strongly it turns.
	private static void Measure(Aircraft aircraft)
	{
		bool ship = IsShip(aircraft);
		var parts = aircraft.partLookup.Where(p => p != null && p.mass > 0f).ToList();
		float mass = Mathf.Max(parts.Sum(p => p.mass), 1f), thrust = 0f;
		accel = 5f;
		if (!ship)
		{
			if (aircraft.GetMaxThrust(out thrust)) accel = Mathf.Clamp(thrust / mass, 2f, 30f);
			// Landings don't use the afterburner, and counting it would make the throttle sluggish.
			float dry = aircraft.GetComponentsInChildren<Turbojet>().Sum(e => e.maxThrust / Mathf.Max(e.throttleRemap.y, 0.1f)) + aircraft.GetComponentsInChildren<Turbofan>().Sum(e => e.staticThrust / Mathf.Max(e.throttleRemap.y, 0.1f));
			dryAccel = dry > 0f ? Mathf.Clamp(dry / mass, 2f, accel) : accel;
			Plugin.Log.LogInfo($"{aircraft.definition.unitName}: {accel:F1} m/s2 at full throttle, {dryAccel:F1} without afterburner");
			return;
		}

		Vector3 Local(Vector3 position) => aircraft.transform.InverseTransformPoint(position);
		var center = parts.Aggregate(Vector3.zero, (sum, p) => sum + Local(p.transform.position) * p.mass) / mass;
		float inertia = 1f, torque = 0f;
		foreach (var part in parts)
		{
			var arm = Local(part.transform.position) - center;
			inertia += part.mass * (arm.x * arm.x + arm.z * arm.z);
			foreach (var script in part.GetComponents<MonoBehaviour>().Where(c => c != null && c.GetType().Name == "PlayerShipPropulsion"))
			{
				var fields = Traverse.Create(script);
				thrust += fields.Field<float>("thrust").Value;
				var propeller = fields.Field<Transform>("thrustTransform").Value;
				if (propeller != null) torque += fields.Field<float>("steeringThrust").Value * Mathf.Abs((Local(propeller.position) - center).z);
			}
		}
		accel = thrust > 0f ? Mathf.Clamp(thrust / mass, 0.1f, 5f) : 0.5f;
		shipYaw = torque > 0f ? Mathf.Clamp(torque / inertia, 0.002f, 0.5f) : 0.02f;
		Plugin.Log.LogInfo($"{aircraft.definition.unitName}: {accel:F2} m/s2 at full throttle, {shipYaw:F4} rad/s2 at full rudder");
	}

	private static bool Moved(float now, ref float before)
	{
		// Letting the stick go back to the middle isn't taking over.
		if (Mathf.Abs(now) < Mathf.Abs(before) || now * before < 0f) before = Mathf.Abs(now) < Mathf.Abs(before) ? now : 0f;
		return Mathf.Abs(now - before) > Plugin.StickLimit.Value;
	}

	// Runs each physics step, after the game has read the player's stick.
	internal static void Steer(PilotPlayerState state)
	{
		if (AutoThrottle) HoldSpeed(state);
		if (Protect(state) || !On) return;
		if (aircraft == null || state.pilot.aircraft != aircraft || aircraft.disabled)
		{
			Disengage(null);
			return;
		}
		if (OldAutopilot.IsOn)
		{
			Disengage("Autopilot <b>off</b>: NOAutopilot took over");
			return;
		}
		if ((AltitudeOn && Moved(state.pitchInput, ref pilotPitch)) | (HeadingOn && (Moved(state.rollInput, ref pilotRoll) | Moved(state.yawInput, ref pilotYaw))))
		{
			Disengage("Autopilot <b>off</b>: you have control");
			return;
		}
		if (!ship && (aircraft.radarAlt < 2f && !Landing || aircraft.IsAutoHoverEnabled()))
		{
			Disengage("Autopilot <b>off</b>");
			return;
		}
		if (SpeedOn && (Mathf.Abs(state.simulatedThrottle - pilotThrottle) > 0.1f || OldAutopilot.HasThrottle))
		{
			// The pilot's lever already holds the new position, so don't write over it.
			if (InFormation) CancelTask(false);
			SpeedOn = false;
			if (Landing)
			{
				Disengage("Autopilot <b>off</b>: you have control");
				return;
			}
			if (Nozzles.Flying)
			{
				Disengage("Autopilot <b>off</b>: you have control");
				return;
			}
			Plugin.Say("Autopilot: speed is manual");
		}

		var now = Read(aircraft);
		float dt = Time.fixedDeltaTime, bank = ship ? 0f : BankLimit(aircraft);
		if (OnPad)
		{
			if (PadLanding.Step(Rotary ? Helicopter.Settle(TargetSpeed) : TargetSpeed, dt)) FlyToPad(now, LandingBank, dt);
			else CancelTask(false);
			return;
		}
		if (Landing)
		{
			if (Autoland.Step(dt)) FlyLanding(now, dt);
			else CancelTask(false);
			return;
		}
		if (InFormation)
		{
			FlyFormation(now, dt);
			return;
		}
		float limit = bank;
		if (HeadingOn && RouteMap.Holding) FlyHold(now, ref bank);
		else if (HeadingOn && onRoute) Navigate(now, bank);
		PlanRoute(now);
		if (!ship)
		{
			bool wasSlow = Nozzles.Flying, slow = Nozzles.Choose(aircraft, TargetSpeed, AltitudeOn && HeadingOn && SpeedOn, now);
			if (slow)
			{
				FlySlowly(now, wasSlow, dt);
				return;
			}
			if (wasSlow) plane.Reset(now);
		}
		var input = aircraft.GetInputs();
		if (ship)
		{
			// BOTE adds pitch to the engine power and roll to the rudder.
			if (SpeedOn) input.pitch = 0f;
			input.roll = 0f;
			input.yaw = ShipLaw.Heading(now, new Authority { Yaw = shipYaw }, track);
		}
		else
		{
			bool climbing = Climbing;
			Climbing = AltitudeOn && Vertical.Mode != VerticalMode.Terrain && SpeedPlan.Climbing(Climbing, Altitude - now.Altitude);
			if (climbing && !Climbing && twoSpeeds)
			{
				Vertical.Capture(now);
				Plugin.Log.LogInfo($"Altitude capture: {now.Altitude:F0} of {Altitude:F0} m, {now.ClimbRate:F1} m/s, speed {now.Speed:F0} to {TargetSpeed:F0} m/s");
			}
			var authority = PlaneAuthority(aircraft);
			if (AltitudeOn && Vertical.Mode == VerticalMode.Terrain && past != null) bank = Mathf.Min(bank, TerrainFlight.MaxBank(now.Altitude - past[past.Length - 1], 0.5f * aircraft.definition.width));
			if (HeadingOn) (input.roll, input.yaw) = plane.Track(now, authority, track, bank, dt);
			if (AltitudeOn && Vertical.Mode == VerticalMode.Terrain) input.pitch = -FollowTerrain(now, authority, limit, dt);
			else if (AltitudeOn && descending) input.pitch = -plane.Climb(now, authority, descent, dt);
			else if (AltitudeOn) input.pitch = -Vertical.Step(plane, now, authority, Altitude, TargetSpeed, ClimbLimit(now, Plugin.MaxClimb.Value), now.Speed * Mathf.Sin(Plugin.MaxDescent.Value * Mathf.Deg2Rad), ClimbLimit(now, 45f), dt);
		}
		if (!SpeedOn) return;
		// Above 0.9, BOTE's engines jump to several times their normal power.
		if (!ship && Vertical.Mode == VerticalMode.LevelChange) throttle.MoveTo(Altitude > now.Altitude ? Plugin.MaxThrottle.Value : 0.01f, now.Speed, accel, dt);
		else if (ship) throttle.Step(now.Speed, TargetSpeed, accel, true, 0f, Plugin.MaxThrottle.Value, dt);
		else throttle.Cruise(now.Speed, TargetSpeed, accel, dryAccel, Plugin.MaxThrottle.Value, dt);
		input.throttle = throttle.Throttle;
	}

	private static Authority PlaneAuthority(Aircraft aircraft)
	{
		if (Helicopter.Is(aircraft)) return Helicopter.Authority;
		var wire = aircraft.GetControlsFilter().flyByWire;
		float density = aircraft.airDensity / 1.225f, speed = aircraft.speed;
		return new Authority
		{
			PitchRate = Laws.StickPitchRate(speed, density, wire.gLimitPositive, wire.cornerSpeed, wire.maxPitchAngularVel, wire.limitFactorSmoothed),
			RollRate = Laws.StickRollRate(speed, density, wire.cornerSpeed, wire.maxRollAngularVel, wire.maxRollSpeed, wire.rollTightness),
		};
	}

	private static Aircraft guarded;
	private static bool climbingOut;
	private static float nextCheck, lastCheck;

	internal static bool Guarding => guard.Active && Time.timeSinceLevelLoad - lastCheck is >= 0f and < 0.5f;

	// Runs each physics step, also while the player flies by hand. Returns true while it is pulling up.
	private static bool Protect(PilotPlayerState state)
	{
		var a = state.pilot.aircraft;
		float time = Time.timeSinceLevelLoad;
		if (!Plugin.Guard.Value || a == null || a.disabled || Landing || IsShip(a) || a.pilots[0].pilotType is Pilot.PilotType.Helo or Pilot.PilotType.Tiltwing
			|| Nozzles.Flying || !a.GetControlsFilter().flyByWire.Enabled || a.gearState != LandingGear.GearState.LockedRetracted || a.IsAutoHoverEnabled() || OldAutopilot.HasGuard
			// Slower than this, it may be hovering on its nozzles.
			|| a.speed < a.GetAircraftParameters().landingSpeed)
		{
			guard.Reset();
			return false;
		}
		if (guarded != a)
		{
			guarded = a;
			guard.Reset();
			if (aircraft != a) Measure(a);
		}
		var wire = a.GetControlsFilter().flyByWire;
		var now = Read(a);
		var authority = PlaneAuthority(a);
		lastCheck = time;
		if (time >= nextCheck || time < nextCheck - 1f)
		{
			nextCheck = time + 0.1f;
			bool before = guard.Active;
			var here = a.GlobalPosition();
			var across = new Vector2(Mathf.Cos(now.Track), -Mathf.Sin(now.Track)) * 15f;
			var centre = new Vector2(here.x, here.z);
			float Below(Vector2 point) => Mathf.Max(Ground.Height(centre + point), Ground.Height(centre + point + across), Ground.Height(centre + point - across));
			// Too high for the ground to matter soon.
			if (!before && a.radarAlt > 200f + 15f * now.Speed) return false;
			guard.Check(now, authority, wire.gLimitPositive, wire.cornerSpeed, 1.1f * a.GetAircraftParameters().landingSpeed, TerrainFlight.Slope(dryAccel),
				On && AltitudeOn && Vertical.Mode == VerticalMode.Terrain, Below);
			if (guard.Active != before) Plugin.Log.LogInfo($"GCAS {(before ? "done" : "pulling up")}: {a.radarAlt:F0} m above the ground, {now.Speed:F0} m/s, climbing {now.ClimbRate:F0} m/s, bank {now.Bank * Mathf.Rad2Deg:F0}, {(On ? "autopilot" : "by hand")}");
			if (before && !guard.Active && On) Resume(now);
		}
		if (!guard.Active) return false;
		var (pitch, roll) = GuardLaw.Recover(now, authority, wire.gLimitPositive, wire.cornerSpeed);
		var input = a.GetInputs();
		input.pitch = -pitch;
		input.roll = roll;
		input.yaw = 0f;
		climbingOut = now.Speed < wire.cornerSpeed && now.ClimbRate > -0.1f * now.Speed;
		return true;
	}

	// Going back to the old altitude would fly into the same ground again.
	private static void Resume(in FlightState now)
	{
		plane.Reset(now);
		terrain.Reset(now);
		Wingman.Law.Reset(now);
		if (InFormation || !AltitudeOn || ship || Vertical.Mode == VerticalMode.Terrain) return;
		Altitude = Mathf.Max(Altitude, now.Altitude);
		Vertical.Select(VerticalMode.Altitude, now);
		Plugin.Say($"Ground ahead: now holding {UnitConverter.AltitudeReading(Altitude)}");
	}

	private static float nextPlan;
	private static readonly float[] heights = new float[TerrainLaw.Count];
	// Heights of the ground behind the plane.
	private static float[] past;

	// Returns stick, nose up positive.
	private static float FollowTerrain(in FlightState now, in Authority authority, float bank, float dt)
	{
		var wire = aircraft.GetControlsFilter().flyByWire;
		float pull = TerrainFlight.Pull(wire.gLimitPositive, wire.cornerSpeed, now.Speed);
		nextPlan -= dt;
		if (nextPlan <= 0f)
		{
			nextPlan = TerrainLaw.Step;
			LookAhead(now, bank);
			terrain.Plan(heights, now.Speed, TerrainFlight.Push, pull, TerrainFlight.Slope(dryAccel));
		}
		return terrain.Steer(now, authority, TerrainFlight.Push, pull, ClimbLimit(now, 45f), now.Speed * Mathf.Sin(Plugin.MaxDescent.Value * Mathf.Deg2Rad), dt);
	}

	// The lowest allowed heights along the way it is going to fly, turns included.
	private static void LookAhead(in FlightState now, float bank)
	{
		var here = aircraft.GlobalPosition();
		var position = new Vector2(here.x, here.z);
		float speed = Mathf.Max(now.Speed, 20f), heading = now.Track, turn = Laws.G * Mathf.Tan(bank) / speed;
		var (radius, leg) = HoldSize(aircraft);
		var hold = RouteMap.Holding ? RouteMap.Hold.Copy() : null;
		int next = 0;
		float wing = 0.5f * aircraft.definition.width, banked = now.Bank, below = 0f;
		for (int i = TerrainLaw.Behind; i < heights.Length; i++)
		{
			float distance = (i - TerrainLaw.Behind) * TerrainLaw.Step * speed, wide = 15f + 0.03f * distance, target = HeadingOn ? track : heading;
			Vector2 along = new(Mathf.Sin(heading), Mathf.Cos(heading)), across = new(along.y, -along.x), third = speed * TerrainLaw.Step / 3f * along;
			heights[i] = Mathf.Max(Ground.Height(position), Ground.Height(position + third + wide * across), Ground.Height(position + third - wide * across), Ground.Height(position - third + wide * across), Ground.Height(position - third - wide * across));
			if (HeadingOn && hold == null && onRoute)
			{
				Vector2 To(int p) => new(RouteMap.Points[p].x - position.x, RouteMap.Points[p].z - position.y);
				while (next < RouteMap.Points.Count && Route.Passed(To(next), next + 1 < RouteMap.Points.Count ? To(next + 1) : null, along, speed / turn, 2f * speed)) next++;
				target = heading;
				if (next < RouteMap.Points.Count) target = Mathf.Atan2(To(next).x, To(next).y);
				else if (RouteMap.Hold != null) hold = RouteMap.Hold.Copy();
			}
			if (HeadingOn && hold != null) target = hold.Track(position, heading, speed, radius, leg, PlaneLaw.TurnGain, true);
			float rate = Mathf.Clamp(PlaneLaw.TurnGain * Laws.AngleError(heading, target), -turn, turn);
			heading += rate * TerrainLaw.Step;
			position += TerrainLaw.Step * speed * new Vector2(Mathf.Sin(heading), Mathf.Cos(heading));
			if (i == TerrainLaw.Behind) below = heights[i];
			heights[i] += TerrainFlight.Clear(Plugin.TerrainHeight.Value, heights[i], wing, banked);
			// Rolls out of the bank it has now, or into the one for the turn.
			banked = Mathf.MoveTowards(banked, Mathf.Atan(rate * speed / Laws.G), 0.3f * TerrainLaw.Step);
		}
		if (past == null) past = Enumerable.Repeat(below, TerrainLaw.Behind + 1).ToArray();
		System.Array.Copy(past, 1, past, 0, past.Length - 1);
		past[past.Length - 1] = below;
		for (int i = 0; i < TerrainLaw.Behind; i++) heights[i] = past[i] + TerrainFlight.Clear(Plugin.TerrainHeight.Value, past[i], wing, now.Bank);
	}

	private static void FlyFormation(in FlightState now, float dt)
	{
		// Leaders bank steeper than the autopilot's own limit, and a wingman has to keep up.
		var wire = aircraft.GetControlsFilter().flyByWire;
		float bank = FormationLaw.MaxBank(now.Speed, wire.gLimitPositive, wire.cornerSpeed);
		string problem = Wingman.Step(aircraft, now, PlaneAuthority(aircraft), bank, dt, out var stick);
		if (problem != null)
		{
			Plugin.Log.LogInfo($"Formation: ended, {problem}");
			CancelTask(false);
			Plugin.Say($"Formation <b>off</b>: {problem}");
			return;
		}
		bool wasSlow = Nozzles.Flying;
		if (Nozzles.Choose(aircraft, Wingman.Law.Speed, true, now))
		{
			HangOnNozzles(now, Wingman.Law.Wanted, Wingman.Law.Change, Wingman.Law.Heading, dt);
			return;
		}
		if (wasSlow) Wingman.Law.Reset(now);
		var input = aircraft.GetInputs();
		input.pitch = -stick.pitch;
		input.roll = stick.roll;
		input.yaw = stick.yaw;
		Climbing = false;
		throttle.Approach(aircraft.rb.linearVelocity.magnitude, Wingman.Law.Speed, dryAccel, Plugin.MaxThrottle.Value, dt, 6f);
		input.throttle = throttle.Throttle;
	}

	private static float course, floor, nextLook;
	private static (float climb, float speed) clear;

	// The normal modes at speeds where the wings no longer carry the plane.
	private static void FlySlowly(in FlightState now, bool before, float dt)
	{
		if (!before) course = now.Track;
		Climbing = false;
		var velocity = aircraft.rb.linearVelocity;
		nextLook -= dt;
		if (nextLook <= 0f)
		{
			nextLook = 0.5f;
			var here = aircraft.GlobalPosition();
			floor = 0f;
			for (float t = 0f; t <= 10f; t += 0.5f) floor = Mathf.Max(floor, Ground.Height(new Vector2(here.x + t * velocity.x, here.z + t * velocity.z)));
			// Where it goes now and where it is turning to.
			float over = new Vector2(velocity.x, velocity.z).magnitude;
			clear = SlowLaw.Clear(now.Altitude, over, TargetSpeed, Nozzles.Slowest(aircraft), t => Mathf.Max(
				Ground.Height(new Vector2(here.x + t * velocity.x, here.z + t * velocity.z)), Ground.Height(new Vector2(here.x + t * over * Mathf.Sin(course), here.z + t * over * Mathf.Cos(course)))));
		}
		float turning = Mathf.Clamp(Laws.AngleError(course, track), -1f, 1f) * Mathf.Min(0.35f, (Rotary ? Laws.G * Mathf.Tan(BankLimit(aircraft)) : 2f) / Mathf.Max(now.Speed, 5f));
		course += turning * dt;
		bool terrain = Vertical.Mode == VerticalMode.Terrain;
		float error = (terrain ? floor + Plugin.TerrainHeight.Value : Altitude) - now.Altitude, climb = SlowLaw.Closing(error, 0.3f, 1f);
		if (Vertical.Mode == VerticalMode.VerticalSpeed)
		{
			float rate = Vertical.ClimbRate;
			if (Mathf.Abs(error) < 5f) Vertical.Select(VerticalMode.Altitude, now);
			else climb = rate * error > 0f ? Mathf.Sign(rate) * Mathf.Min(Mathf.Abs(rate), Mathf.Abs(climb)) : rate;
		}
		else if (descending) climb = descent;
		// Never lower than 20 m above what lies ahead, and no faster than it can climb over that.
		climb = Mathf.Max(Mathf.Clamp(climb, -6f, 6f), clear.climb);
		float speed = Mathf.Clamp(Rotary ? Helicopter.Settle(TargetSpeed) : TargetSpeed, Nozzles.Slowest(aircraft), Mathf.Max(clear.speed, Nozzles.Slowest(aircraft)));
		// The game shows speed over the ground, so helicopters fly that. Jets need the speed through the air for their wings, except when hovering over one place.
		HangOnNozzles(now, speed * new Vector3(Mathf.Sin(course), 0f, Mathf.Cos(course)) + climb * Vector3.up + (Rotary ? 0f : Mathf.InverseLerp(5f, 15f, speed)) * Flat(aircraft.GetWindVelocity()),
			Rotary ? speed * turning * new Vector3(Mathf.Cos(course), 0f, -Mathf.Sin(course)) : Vector3.zero, course, dt);
	}

	private static Vector3 Flat(Vector3 v) => new(v.x, 0f, v.z);

	private static void HangOnNozzles(in FlightState now, Vector3 wanted, Vector3 push, float heading, float dt, bool landing = false)
	{
		if (Rotary)
		{
			throttle.Reset(now.Speed, Helicopter.Fly(now, wanted, push, heading, dt));
			aircraft.GetInputs().throttle = throttle.Throttle;
			return;
		}
		var velocity = aircraft.rb.linearVelocity;
		var nose = aircraft.cockpit.xform.forward;
		float alpha = landing && PadLanding.Law.Phase == PadPhase.Down ? PadLaw.Level : Mathf.Min(8f, 0.7f * aircraft.GetControlsFilter().flyByWire.alphaLimiter) * Mathf.Deg2Rad;
		// A landing has already checked that it can hover.
		Nozzles.Law.Least = landing ? 0f : Nozzles.Slowest(aircraft);
		var (pitch, roll, yaw) = Nozzles.Law.Step(now, PlaneAuthority(aircraft), Nozzles.Read(), velocity, wanted, push, velocity - aircraft.GetWindVelocity(), Mathf.Atan2(nose.x, nose.z), heading, alpha, dt);
		var input = aircraft.GetInputs();
		input.pitch = -pitch;
		input.roll = roll;
		input.yaw = yaw;
		throttle.Reset(now.Speed, Nozzles.Move(input));
		input.throttle = throttle.Throttle;
	}

	private static float brake;

	// Steeper turns at landing speeds come too close to the stall.
	private static float LandingBank => Mathf.Min(BankLimit(aircraft), 30f * Mathf.Deg2Rad);

	private static void FlyToPad(FlightState now, float bank, float dt)
	{
		var law = PadLanding.Law;
		var input = aircraft.GetInputs();
		if (law.Cut)
		{
			// The wheels touch: let it sit down, and lower the nose while the engine runs down.
			input.pitch = Mathf.Clamp(now.Pitch > 0.01f ? 0.08f / PlaneAuthority(aircraft).PitchRate : 0f, 0f, 0.3f);
			input.roll = input.yaw = 0f;
			input.throttle = 0f;
			input.brake = brake = 1f;
			throttle.Reset(0f, 0f);
			if (law.Phase == PadPhase.Landed) Disengage("Landed, autopilot <b>off</b>");
			return;
		}
		brake = 0f;
		bool wasSlow = Nozzles.Flying;
		if (Nozzles.Choose(aircraft, law.Speed, true, now))
		{
			HangOnNozzles(now, law.Wanted, Vector3.zero, law.Course, dt, true);
			return;
		}
		if (wasSlow) plane.Reset(now);
		var authority = PlaneAuthority(aircraft);
		var (roll, yaw) = plane.Track(now, authority, law.Track, bank, dt);
		input.pitch = -plane.Altitude(now, authority, PadLanding.Altitude, ClimbLimit(now, Plugin.MaxClimb.Value), now.Speed * Mathf.Sin(Plugin.MaxDescent.Value * Mathf.Deg2Rad), dt);
		input.roll = roll;
		input.yaw = yaw;
		throttle.Approach(now.Speed, law.Speed, dryAccel, Plugin.MaxThrottle.Value, dt, 5f, -4f);
		input.throttle = throttle.Throttle;
	}

	private static void FlyLanding(FlightState now, float dt)
	{
		var landing = Autoland.Landing;
		var input = aircraft.GetInputs();
		var authority = PlaneAuthority(aircraft);
		var data = aircraft.GetAircraftParameters();
		var velocity = Autoland.Velocity;
		// Over a deck, the game measures speed against the deck, and the runway itself moves.
		float airspeed = (aircraft.rb.linearVelocity - aircraft.GetWindVelocity()).magnitude;
		now.Speed = aircraft.rb.linearVelocity.magnitude;
		now.Track = Mathf.Atan2(velocity.x, velocity.z);
		bool rolling = landing.Phase is LandingPhase.Rollout or LandingPhase.Stopped;

		var (roll, yaw) = plane.Track(now, authority, landing.Track, rolling ? 0f : landing.Bank(airspeed), dt, landing.TurnGain);
		input.roll = roll;
		input.yaw = yaw;
		if (rolling)
		{
			var nose = aircraft.cockpit.xform.forward;
			input.yaw = Mathf.Clamp(1.5f * Laws.AngleError(Mathf.Atan2(nose.x, nose.z), landing.Track), -0.3f, 0.3f);
			// Lowers the nose gently.
			input.pitch = Mathf.Clamp(now.Pitch > 0.01f ? 0.05f / authority.PitchRate : 0f, 0f, 0.3f);
		}
		else input.pitch = -(landing.UseClimb
			? plane.Climb(now, authority, landing.Climb, dt, landing.ClimbAccel)
			: plane.Altitude(now, authority, Autoland.Altitude, landing.ClimbLimit(airspeed, Plugin.MaxClimb.Value * Mathf.Deg2Rad), now.Speed * Mathf.Sin(Plugin.MaxDescent.Value * Mathf.Deg2Rad), dt));

		if (rolling) throttle.Reset(airspeed, landing.FullPower ? 1f : 0f);
		else if (landing.FullPower) throttle.MoveTo(Plugin.MaxThrottle.Value, airspeed, accel, dt);
		else if (landing.Idle) throttle.MoveTo(0f, airspeed, accel, dt);
		else throttle.Approach(airspeed, landing.Speed, dryAccel, Plugin.MaxThrottle.Value, dt, landing.OpenBrakes, landing.ShutBrakes);
		bool reverser = aircraft.GetControlsFilter().ReverseThrust && !data.verticalLanding;
		// Nozzles forward, no reverse thrust. Other aircraft use this axis for their wing sweep, which looks after itself.
		if (reverser || data.verticalLanding) input.customAxis1 = 1f;
		if (reverser && landing.Phase == LandingPhase.Rollout && landing.Brake > 0f && velocity.magnitude > 20f)
		{
			input.customAxis1 = 0f;
			throttle.Reset(airspeed, 1f);
		}
		input.throttle = throttle.Throttle;
		input.brake = brake = landing.Brake;
		if (landing.Phase != LandingPhase.Stopped) return;
		throttle.Reset(0f, 0f);
		input.throttle = 0f;
		Disengage("Landed, autopilot <b>off</b>");
	}

	// The game sets this from the pilot's brake key every frame.
	internal static void Brake(ControlInputs input)
	{
		if (Landing && aircraft != null && input == aircraft.GetInputs()) input.brake = Mathf.Max(input.brake, brake);
	}

	internal static void Throttle(ControlInputs input)
	{
		if (SpeedOn && aircraft != null && input == aircraft.GetInputs()) input.throttle = throttle.Throttle;
		if (Guarding && climbingOut) input.throttle = Mathf.Max(input.throttle, Plugin.MaxThrottle.Value);
	}

	// Climbs less steeply when the engine can't keep the speed up, and lowers the nose before a stall.
	private static float ClimbLimit(in FlightState now, float steepest)
	{
		float climb = now.Speed * Mathf.Sin(steepest * Mathf.Deg2Rad);
		if (SpeedOn) climb *= Mathf.Lerp(0.2f, 1f, Mathf.InverseLerp(0.75f * TargetSpeed, 0.9f * TargetSpeed, now.Speed));
		float landing = aircraft.GetAircraftParameters().landingSpeed;
		return Mathf.Lerp(-5f, climb, Mathf.InverseLerp(0.8f * landing, 1.05f * landing, now.Speed));
	}

	private static void FlyHold(in FlightState now, ref float bank)
	{
		var hold = RouteMap.Hold;
		var here = aircraft.GlobalPosition();
		var (radius, leg) = HoldSize(aircraft);
		hold.RightTurns = Plugin.HoldTurns.Value == TurnDirection.Right;
		bool outbound = hold.OnOutbound;
		track = hold.Track(new Vector2(here.x, here.z), now.Track, now.Speed, radius, leg, ship ? ShipLaw.TurnGain : PlaneLaw.TurnGain, !ship);
		if (outbound != hold.OnOutbound) Plugin.Log.LogInfo($"Hold: {(outbound ? "inbound" : "outbound")} turn at {now.Speed:F0} m/s, radius {radius:F0} m, bank limit {bank * Mathf.Rad2Deg:F0}");
		if (!ship && !hold.RollingOut) bank = Hold.TurnBank(now.Speed, bank);
	}

	private static void Navigate(in FlightState now, float bank)
	{
		var here = aircraft.GlobalPosition().AsVector3();
		Vector2 To(int i) => new(RouteMap.Points[i].x - here.x, RouteMap.Points[i].z - here.z);
		var velocity = new Vector2(Mathf.Sin(now.Track), Mathf.Cos(now.Track));
		// Ships need about 40 seconds for a turn, so their turning circle grows with their speed.
		float radius = ship ? now.Speed * 40f : now.Speed * now.Speed / (Laws.G * Mathf.Tan(bank));
		while (RouteMap.Points.Count > 0 && Route.Passed(To(0), RouteMap.Points.Count > 1 ? To(1) : null, velocity, radius, ship ? 100f : 2f * now.Speed))
			RouteMap.RemoveFirst();
		if (RouteMap.Points.Count == 0)
		{
			onRoute = false;
			track = now.Track;
			if (RouteMap.Hold != null)
			{
				RouteMap.Holding = true;
				Plugin.Say("Autopilot: at the hold");
				return;
			}
			Plugin.Say("Autopilot: end of route, holding heading");
			return;
		}
		var to = To(0);
		track = Mathf.Atan2(to.x, to.y);
	}
}

internal static class Ground
{
	// Height above the sea of whatever stands at this point (east, north), at least the sea itself.
	internal static float Height(Vector2 point, bool ships = true)
	{
		var top = new GlobalPosition(point.x, 9000f, point.y).ToLocalPosition();
		int mask = ships ? PhysicsLayers.StaticsMask | PhysicsLayers.ShipsMask : PhysicsLayers.StaticsMask;
		return Physics.Raycast(top, Vector3.down, out var hit, 9000f, mask) ? hit.point.GlobalY() : 0f;
	}
}

[HarmonyPatch(typeof(PilotPlayerState))]
internal static class PilotPatches
{
	[HarmonyPatch(nameof(PilotPlayerState.PlayerAxisControls)), HarmonyPostfix, HarmonyPriority(Priority.Last)]
	private static void Axes(PilotPlayerState __instance) => Flight.Steer(__instance);

	[HarmonyPatch(nameof(PilotPlayerState.PlayerControls)), HarmonyPostfix]
	private static void Brakes(PilotPlayerState __instance) => Flight.Brake(__instance.controlInputs);

	[HarmonyPatch(nameof(PilotPlayerState.PlayerThrottleAxis1Controls)), HarmonyPrefix]
	private static void BeforeThrottle(PilotPlayerState __instance, out float __state) => __state = __instance.controlInputs.customAxis1;

	[HarmonyPatch(nameof(PilotPlayerState.PlayerThrottleAxis1Controls)), HarmonyPostfix, HarmonyPriority(Priority.Last)]
	private static void Throttle(PilotPlayerState __instance, float __state)
	{
		Flight.Throttle(__instance.controlInputs);
		// The game moves nozzles and reverse thrust with the same arrow keys.
		if ((!Flight.On && !Flight.AutoThrottle) || (!Plugin.SpeedKeyDown && !Nozzles.Flying)) return;
		int turn = Plugin.NozzleKeys;
		if (turn != 0 && Nozzles.Flying)
		{
			Plugin.Say($"The autopilot needs the {Nozzles.Part} {(Nozzles.Part == "fans" ? "" : "at this speed")}".TrimEnd());
			turn = 0;
		}
		if (turn != 0)
		{
			Nozzles.ByHand = true;
			Nozzles.TakeOver(__instance.pilot.aircraft);
		}
		__instance.controlInputs.customAxis1 = Mathf.Clamp01(__state + turn * Time.deltaTime);
	}
}
