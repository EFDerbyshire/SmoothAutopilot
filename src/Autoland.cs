using System.Linq;
using UnityEngine;

namespace SmoothAutopilot;

// Finds a runway for `Landing` and reads what it needs from the game. Flight steers.
internal static class Autoland
{
	private const float GroundMargin = 120f;

	internal static Landing Landing { get; private set; }
	internal static bool On => Landing != null;

	private static Aircraft aircraft;
	private static Airbase airbase;
	private static Airbase.Runway.RunwayUsage runway;
	private static RunwayQuery query;
	private static LandingGear[] gear = { };
	private static TailHook[] hooks = { };
	private static LandingPhase shown;
	private static string waiting;
	private static int choice;
	private static bool registered, blocked;
	private static float nextCheck, nextLog, floor;

	// Fast planes float further, so they aim for a point closer to the start of the runway.
	private static float nearer;
	private static Vector3 Touchdown => runway.GetTouchdownPoint().AsVector3() - nearer * runway.GetDirection().normalized;

	// Height of the aircraft's centre that puts its wheels at the height the landing asks for.
	internal static float Altitude => Touchdown.y + aircraft.definition.spawnOffset.y + Landing.Height;

	// Clear of the runway's surroundings after a landing is called off.
	internal static float SafeAltitude => airbase == null || Landing.Phase == LandingPhase.Pattern ? 0f : Touchdown.y + 200f;

	internal static string Name
	{
		get
		{
			string place = airbase.TryGetAttachedUnit(out var unit) ? unit.unitName : airbase.SavedAirbase?.DisplayName;
			return string.IsNullOrEmpty(place) ? runway.GetName() : $"{place}, {runway.GetName()}";
		}
	}

	private static string GoingAround => Landing.Hook ? "wave off" : "going around";

	internal static string Status
	{
		get
		{
			if (airbase == null) return "LAND";
			string phase = Landing.Phase switch
			{
				LandingPhase.Pattern when !Landing.Early && Landing.Waiting == null => "downwind",
				LandingPhase.Initial => "initial",
				LandingPhase.Break => "break",
				LandingPhase.Pattern => Landing.Waiting == null ? $"inbound, {UnitConverter.SpeedReading(Landing.Speed)}" : $"holding, {Landing.Waiting}",
				LandingPhase.Final => "final",
				LandingPhase.Flare => "flare",
				LandingPhase.GoAround => GoingAround,
				_ => "rollout",
			};
			return $"LAND {Name}, {(!Landing.Hook ? "" : Landing.Overhead ? "CASE I, " : "CASE III, ")}{phase}, {UnitConverter.DistanceReading(Vector3.Distance(aircraft.GlobalPosition().AsVector3(), Touchdown))}";
		}
	}

	// `next` picks the next nearest airbase instead of the nearest one. Returns what is wrong, or null.
	internal static string Start(Aircraft a, float maxBank, bool next)
	{
		int wanted = next && On ? choice + 1 : 0;
		var data = a.GetAircraftParameters();
		bool hook = a.weaponManager.HasTailHook();
		// The same landing speed as the game's AI, 5 m/s faster for safety.
		speed = Mathf.Sqrt(Mathf.Clamp(a.GetMass() / a.definition.aircraftInfo.maxWeight, 0.2f, 1f)) * data.landingSpeed + 5f;
		query = new RunwayQuery
		{
			RunwayType = RunwayQueryType.Landing,
			// Aircraft that can land vertically have the runway they need for a short takeoff in `takeoffDistance`.
			MinSize = Mathf.Max(data.verticalLanding ? 0f : data.takeoffDistance, Landing.StoppingDistance(speed)),
			// Without a hook, a carrier's landing deck is always too short.
			LandingSpeed = 1000f,
			TailHook = hook,
		};
		var here = a.transform.position;
		var bases = a.NetworkHQ == null ? new() : a.NetworkHQ.GetAirbases().Where(b => b.RequestLanding(a, query).HasValue && b.IsSuitable(query))
			.OrderBy(b => (b.center.position - here).sqrMagnitude).ToList();
		if (bases.Count == 0) return data.verticalLanding || !hook ? "No friendly runway is long enough to land on" : "No friendly runway to land on";
		Stop();
		aircraft = a;
		choice = wanted % bases.Count;
		airbase = bases[choice];
		runway = airbase.RequestLanding(a, query).Value;

		gear = a.GetComponentsInChildren<LandingGear>();
		hooks = a.GetComponentsInChildren<TailHook>();
		Begin(maxBank);
		return null;
	}

	private static float speed;

	// Also to start over after choosing CASE I or CASE III.
	internal static void Begin(float maxBank)
	{
		bool hook = query.TailHook;
		nearer = 0f;
		float before = Vector3.Distance(runway.GetStart().GlobalPosition().AsVector3(), Touchdown);
		nearer = Mathf.Clamp(6f * (speed - 80f), 0f, Mathf.Max(before - 100f, 0f));
		before -= nearer;
		var touchdown = Touchdown;
		Landing = new Landing(Heading, speed, maxBank, runway.Runway.Length, before, runway.Runway.GetWidth(), hook && runway.Runway.Arrestor, hook && runway.Runway.Arrestor && Plugin.Recovery.Value == CarrierLanding.CaseI);
		shown = LandingPhase.Pattern;
		blocked = false;
		nextCheck = nextLog = 0f;
		Landing.Start(Read(), point => Height(point, touchdown));
		Plugin.Log.LogInfo($"Autoland: {Name}, {runway.Runway.Length:F0} x {runway.Runway.GetWidth():F0} m, heading {Heading * Mathf.Rad2Deg:F0}, {(Landing.Hook ? $"with hook, {Plugin.Recovery.Value}, " : "")}approach at {speed:F0} m/s, turn radius {Landing.Radius:F0} m");
	}

	internal static void Stop()
	{
		Register(false);
		Landing = null;
		airbase = null;
	}

	// Tells the airbase, so that its ship stops turning and other aircraft wait. Only the host can also take it back.
	private static void Register(bool on)
	{
		if (registered == on) return;
		registered = on;
		if (airbase == null || aircraft == null) return;
		airbase.RpcRegisterUsage(aircraft, on, runway.Runway.index);
		if (!on) runway.Runway.DeregisterLanding(aircraft);
	}

	private static void Reserve()
	{
		if (airbase.IsServer) Register(true);
	}

	private static float Heading
	{
		get
		{
			var direction = runway.GetDirection();
			return Mathf.Atan2(direction.x, direction.z);
		}
	}

	private static Vector2 Flat(Vector3 v) => new(v.x, v.z);

	internal static Vector3 Velocity => aircraft.rb.linearVelocity - runway.Runway.GetVelocity();

	private static LandingState Read()
	{
		var position = aircraft.GlobalPosition().AsVector3() - Touchdown;
		float height = position.y - aircraft.definition.spawnOffset.y, clearance = height;
		// The game only updates `radarAlt` 10 times a second, which is too slow for a touchdown.
		var from = aircraft.transform.position;
		int solid = PhysicsLayers.StaticsMask | PhysicsLayers.ShipsMask | PhysicsLayers.WaterMask;
		if (height < 100f && Physics.Linecast(from, from - 200f * Vector3.up, out var hit, solid)) clearance = hit.distance - aircraft.definition.spawnOffset.y;
		// Any touch counts: stiff gear, like the Mercator's, hardly gives even under the full weight.
		if (gear.Any(g => g != null && g.WeightOnWheel(0f))) clearance = 0f;
		return new LandingState
		{
			Position = Flat(position),
			Velocity = Flat(Velocity),
			Height = height,
			Clearance = clearance,
			Airspeed = (aircraft.rb.linearVelocity - aircraft.GetWindVelocity()).magnitude,
			ClimbRate = Velocity.y,
			Floor = floor,
			GearDown = aircraft.gearState == LandingGear.GearState.LockedExtended,
			RunwayBlocked = blocked,
			Hooked = hooks.Any(h => h != null && h.hooked),
		};
	}

	// Height above the touchdown point.
	private static float Height(Vector2 point, Vector3 touchdown) => Ground.Height(Flat(touchdown) + point, false) - touchdown.y;

	private static void CheckSurroundings(in LandingState s)
	{
		if (Time.timeSinceLevelLoad < nextCheck) return;
		nextCheck = Time.timeSinceLevelLoad + 0.5f;
		var strip = runway.Runway;
		blocked = !strip.IsSuitable(query) || aircraft.NetworkHQ.GetActiveAircraft(false).Any(other => other != aircraft && other.radarAlt < 1f
			&& Vector3.Distance(other.transform.position, strip.GetNearestPoint(other.transform, false)) < 0.5f * strip.GetWidth());
		floor = 0f;
		if (Landing.Phase is not (LandingPhase.Pattern or LandingPhase.Initial or LandingPhase.Break or LandingPhase.GoAround)) return;
		var touchdown = Touchdown;
		int ahead = Mathf.CeilToInt(s.Velocity.magnitude * 60f / 500f);
		float highest = float.MinValue;
		// Straight on for the first half minute too, because it may still be turning onto the planned path.
		for (int i = 0; i <= ahead / 2; i++) highest = Mathf.Max(highest, Height(s.Position + i * 500f * s.Velocity.normalized, touchdown));
		if (Landing.Phase is LandingPhase.Pattern or LandingPhase.Break) foreach (var point in Landing.Path(s.Position).Take(ahead)) highest = Mathf.Max(highest, Height(point, touchdown));
		// CASE I ends lower than that, over the open sea.
		floor = highest + (Landing.Hook && highest < 2f - touchdown.y ? 40f : GroundMargin);
	}

	// Returns false once there is nothing left to fly to.
	internal static bool Step(float dt)
	{
		if (airbase == null || airbase.disabled || runway.Runway.Start == null)
		{
			Plugin.Say("Autoland <b>off</b>: the runway is gone");
			return false;
		}
		Landing.Heading = Heading;
		var state = Read();
		CheckSurroundings(state);
		state.Floor = floor;
		state.RunwayBlocked = blocked;
		Landing.Step(state, dt);
		if (Landing.Gear && aircraft.gearState == LandingGear.GearState.LockedRetracted) aircraft.SetGear(true);
		if (Landing.Waiting != waiting)
		{
			waiting = Landing.Waiting;
			if (waiting != null)
			{
				Plugin.Say($"Autoland: holding, {waiting}");
				Plugin.Log.LogInfo($"Autoland: holding, {waiting}, at {state.Position}, height {state.Height:F0} m, {state.Airspeed:F0} m/s, pattern speed {Landing.PatternSpeed:F0} m/s");
			}
		}
		if (Landing.Hook && Landing.Near(state.Position)) Reserve();
		if (Landing.Hook && (Landing.Phase == LandingPhase.Final || Landing.Overhead && !Landing.Early) && Time.timeSinceLevelLoad > nextLog)
		{
			nextLog = Time.timeSinceLevelLoad + (Landing.Overhead ? 2f : 5f);
			if (Landing.Overhead) Plugin.Log.LogInfo($"CASE I: {Landing.Phase}, at {state.Position}, height {state.Height:F0} of {(Landing.UseClimb ? Landing.Slope * state.Position.magnitude : Landing.Height):F0} m, {state.Airspeed:F0} of {Landing.Speed:F0} m/s, climbing {state.ClimbRate:F1} m/s, bank {Mathf.DeltaAngle(aircraft.transform.eulerAngles.z, 0f):F0} of {Landing.Bank(state.Airspeed) * Mathf.Rad2Deg:F0}");
			if (Landing.Phase == LandingPhase.Final) Plugin.Log.LogInfo($"Autoland: {Landing.Lineup}, heading {Heading * Mathf.Rad2Deg:F1}, deck speed {Flat(runway.Runway.GetVelocity())}");
		}
		if (Landing.Phase != shown)
		{
			shown = Landing.Phase;
			Plugin.Log.LogInfo($"Autoland: {shown} at {state.Position}, height {state.Height:F1} m, {state.Airspeed:F0} m/s, sinking {-state.ClimbRate:F1} m/s runway heading {Heading * Mathf.Rad2Deg:F1} {(shown is LandingPhase.GoAround or LandingPhase.GaveUp ? Landing.Reason : "")}");
			if (shown == LandingPhase.GoAround) Plugin.Say($"Autoland: {GoingAround}, {Landing.Reason}");
			if (shown == LandingPhase.GaveUp) Plugin.Say($"Autoland <b>off</b>: {Landing.Reason}");
			if (shown == LandingPhase.Final) Reserve();
			if (shown == LandingPhase.GoAround) Register(false);
		}
		return shown != LandingPhase.GaveUp;
	}

	// The planned way, for the map.
	internal static System.Collections.Generic.IEnumerable<Vector2> Path()
	{
		if (airbase == null || aircraft == null) yield break;
		var touchdown = Flat(Touchdown);
		foreach (var point in Landing.Plan(Flat(aircraft.GlobalPosition().AsVector3()) - touchdown)) yield return touchdown + point;
		yield return touchdown;
	}
}
