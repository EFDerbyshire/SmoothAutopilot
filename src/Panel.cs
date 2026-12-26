using System;
using System.Globalization;
using System.Linq;
using Rewired;
using UnityEngine;

namespace SmoothAutopilot;

// The window with the autopilot's settings. A field shows the current value, clears on a click, and applies on Enter or when left.
internal static class Panel
{
	private const CursorFlags Pointer = (CursorFlags)0x200; // The game doesn't use this one.
	private const float Width = 330f, HoldWidth = 230f;

	private static bool open, typing, mouseTaken;
	private static Rect window = new(40f, 300f, Width, 0f);
	private static VerticalMode shownMode;
	private static bool shownHold, shownSpeeds, shownFormation, shownRecovery;
	private static int shownPoints;
	private static string editing, buffer = "";
	private static Action<float> apply;

	private static float Scale => Mathf.Max(Screen.height / 1080f, 0.6f);

	internal static bool UnderMouse => open && window.Contains(new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y) / Scale);

	internal static void Toggle()
	{
		open = !open && GameManager.GetLocalAircraft(out _);
		Cancel();
	}

	// Runs every frame, also while the game or another mod has the keyboard.
	internal static void Update()
	{
		if (open && (GameplayUI.GameIsPaused || !GameManager.GetLocalAircraft(out _))) open = false;
		if (!open) Cancel();

		// The chat does the same, and other mods look at its flag before they use a key.
		bool wantsKeys = editing != null;
		if (wantsKeys != typing && (wantsKeys || !Input.anyKey))
		{
			typing = wantsKeys;
			CursorManager.SetFlag(CursorFlags.Chat, typing);
			SetMaps(ControllerType.Keyboard, !typing);
		}
		// Clicks on the panel must not fire weapons. The big map needs the mouse itself.
		bool wantsMouse = open && !DynamicMap.mapMaximized;
		// Every frame while open, because the chat switches the mouse back on when it closes.
		if (wantsMouse || mouseTaken) SetMaps(ControllerType.Mouse, !wantsMouse);
		mouseTaken = wantsMouse;
		if (CursorManager.GetFlag(Pointer) != open) CursorManager.SetFlag(Pointer, open);
	}

	private static void SetMaps(ControllerType type, bool enabled)
	{
		if (GameManager.playerInput == null) return;
		foreach (var map in GameManager.playerInput.controllers.maps.GetAllMaps(type)) map.enabled = enabled;
	}

	internal static void Draw()
	{
		if (!open) return;
		var before = GUI.matrix;
		GUI.matrix = Matrix4x4.Scale(new Vector3(Scale, Scale, 1f));
		if (Event.current.type == EventType.MouseDown && !window.Contains(Event.current.mousePosition)) Leave(true);
		if (Event.current.type == EventType.Layout && (shownMode != Flight.Vertical.Mode || shownSpeeds != Flight.TwoSpeeds || shownFormation != Flight.InFormation || shownRecovery != Flight.OnCarrier))
		{
			// Unity only ever grows a window by itself.
			shownMode = Flight.Vertical.Mode;
			shownSpeeds = Flight.TwoSpeeds;
			shownFormation = Flight.InFormation;
			shownRecovery = Flight.OnCarrier;
			window.height = 0f;
		}
		bool hold = RouteMap.Hold != null || Listed > 0;
		if (Event.current.type == EventType.Layout && shownPoints != Listed)
		{
			shownPoints = Listed;
			window.height = 0f;
		}
		if (Event.current.type == EventType.Layout && shownHold != hold)
		{
			// The hold and route section opens on the left, so the rest stays where it is.
			shownHold = hold;
			window.x += hold ? -HoldWidth : HoldWidth;
			window.width = window.height = 0f;
		}
		window = GUILayout.Window(0x5A9707, window, Contents, "Autopilot", GUILayout.Width(shownHold ? Width + HoldWidth : Width));
		window.x = Mathf.Clamp(window.x, 0f, Mathf.Max(Screen.width / Scale - window.width, 0f));
		window.y = Mathf.Clamp(window.y, 0f, Mathf.Max(Screen.height / Scale - window.height, 0f));
		GUI.matrix = before;
	}

	private static void Contents(int id)
	{
		var pressed = Event.current;
		if (editing != null && pressed.type == EventType.KeyDown && pressed.keyCode is KeyCode.Return or KeyCode.KeypadEnter or KeyCode.Escape)
		{
			Leave(pressed.keyCode != KeyCode.Escape);
			pressed.Use();
		}

		GUILayout.BeginHorizontal();
		if (shownHold)
		{
			GUILayout.BeginVertical(GUI.skin.box, GUILayout.Width(HoldWidth - 10f));
			if (shownPoints > 0) RouteContents();
			if (RouteMap.Hold != null) HoldContents();
			GUILayout.EndVertical();
		}
		GUILayout.BeginVertical();
		MainContents();
		GUILayout.EndVertical();
		GUILayout.EndHorizontal();

		// Clicking another control or a mode ending by itself also finishes the edit.
		if (editing != null && pressed.type == EventType.Repaint && GUI.GetNameOfFocusedControl() != editing) Leave(true);
		GUI.DragWindow();
	}

	// Rows in the list of waypoints. Ships have no altitude to set.
	private static int Listed => GameManager.GetLocalAircraft(out _) && !Flight.IsShipNow ? Mathf.Min(RouteMap.Points.Count, 8) : 0;

	private static void RouteContents()
	{
		bool metric = PlayerSettings.unitSystem == PlayerSettings.UnitSystem.Metric;
		float feet = metric ? 1f : 3.28084f, knots = metric ? 3.6f : 1.94384f;
		GUILayout.BeginHorizontal();
		GUILayout.Label("ROUTE");
		if (GUILayout.Button("VNAV", Style(Flight.Vnav))) Flight.Vnav = !Flight.Vnav;
		GUILayout.EndHorizontal();
		for (int i = 0; i < shownPoints; i++)
		{
			// The route can get shorter between two passes over the window.
			var point = i < RouteMap.Points.Count ? RouteMap.Points[i] : null;
			GUILayout.BeginHorizontal();
			GUILayout.Label((i + 1).ToString(), GUILayout.Width(16f));
			Field("alt" + i, point == null || point.Altitude <= 0f ? "" : (point.Altitude * feet).ToString("F0"), v => Set(point, Mathf.Max(v / feet, 0f), point.Speed), metric ? "m" : "ft", 58f, 20f);
			Field("spd" + i, point == null || point.Speed <= 0f ? "" : (point.Speed * knots).ToString("F0"), v => Set(point, point.Altitude, Mathf.Max(v / knots, 0f)), metric ? "km/h" : "kt", 45f, 32f);
			GUILayout.EndHorizontal();
		}
		if (RouteMap.Points.Count > shownPoints) GUILayout.Label($"and {RouteMap.Points.Count - shownPoints} more");
	}

	private static void Set(Waypoint point, float altitude, float speed)
	{
		if (point == null) return;
		point.Altitude = altitude;
		point.Speed = speed;
		if (!Flight.Vnav) Flight.Vnav = true;
	}

	private static void HoldContents()
	{
		var hold = RouteMap.Hold;
		GUILayout.Label(!RouteMap.Holding ? "HOLD at the end of the route" : !Flight.On ? "HOLD" : hold.OnOutbound ? "HOLD, outbound" : "HOLD, inbound");
		Row("INBOUND", true, () => Field("inbound", Degrees(hold.Inbound), v => hold.Inbound = v * Mathf.Deg2Rad, "°"));
		Row("OUTBOUND", true, () => GUILayout.Label(Degrees(hold.Inbound + Mathf.PI) + " °"));
		Row("TURNS", true, () =>
		{
			TurnButton("LEFT", TurnDirection.Left);
			TurnButton("RIGHT", TurnDirection.Right);
		});
		Row("LEG", true, () => Field("leg", Plugin.HoldMinutes.Value.ToString("0.##", CultureInfo.InvariantCulture), v => Plugin.HoldMinutes.Value = v, "min"));
		if (GameManager.GetLocalAircraft(out var aircraft))
		{
			var (radius, leg) = Flight.HoldSize(aircraft);
			Row("SIZE", true, () => GUILayout.Label($"{UnitConverter.DistanceReading(leg)} legs, {UnitConverter.DistanceReading(2f * radius)} wide"));
		}
		if (GUILayout.Button("REMOVE HOLD"))
		{
			if (Flight.On && RouteMap.Holding) Flight.ToggleHold();
			else RouteMap.RemoveHold();
		}
	}

	private static string Degrees(float heading) => Mathf.Repeat(Mathf.Round(heading * Mathf.Rad2Deg), 360f).ToString("000");

	private static void TurnButton(string label, TurnDirection turns)
	{
		if (GUILayout.Button(label, Style(Plugin.HoldTurns.Value == turns))) Plugin.HoldTurns.Value = turns;
	}

	private static void MainContents()
	{
		bool on = Flight.On, autoland = Flight.Landing, landing = autoland || Flight.InFormation, plane = on && !Flight.IsShipNow && !landing, metric = PlayerSettings.unitSystem == PlayerSettings.UnitSystem.Metric;
		if (GUILayout.Button(on ? "ON" : "OFF", Style(on))) Flight.Toggle();

		if (!on || !Flight.IsShipNow)
		{
			float feet = metric ? 1f : 3.28084f;
			Row("ALT SEL", plane, () =>
			{
				Field("alt", (Flight.Altitude * feet).ToString("F0"), v => { Flight.Altitude = v / feet; if (Flight.Navigating) Flight.Vnav = false; }, metric ? "m" : "ft");
				if (GUILayout.Button("HOLD", Style(on && Flight.AltitudeOn))) Flight.ToggleAltitude();
			});
			Row("MODE", plane, () =>
			{
				ModeButton("ALT", VerticalMode.Altitude);
				ModeButton("V/S", VerticalMode.VerticalSpeed);
				ModeButton("PITCH", VerticalMode.Pitch);
				ModeButton("FLCH", VerticalMode.LevelChange);
				ModeButton("TERR", VerticalMode.Terrain);
			});
			float climbUnit = metric ? 1f : 60f * 3.28084f;
			switch (Flight.Vertical.Mode)
			{
				case VerticalMode.VerticalSpeed:
					Row("V/S", plane, () => Field("vs", (Flight.Vertical.ClimbRate * climbUnit).ToString(metric ? "F1" : "F0"), v => Flight.Vertical.ClimbRate = v / climbUnit, metric ? "m/s" : "ft/min"));
					break;
				case VerticalMode.Terrain:
					Row("HEIGHT", plane, () => Field("height", (Plugin.TerrainHeight.Value * feet).ToString("F0"), v => Plugin.TerrainHeight.Value = v / feet, metric ? "m" : "ft"));
					break;
				case VerticalMode.Pitch:
					Row("PITCH", plane, () => Field("pitch", (Flight.Vertical.Pitch * Mathf.Rad2Deg).ToString("F1"), v => Flight.Vertical.Pitch = Mathf.Clamp(v, -30f, 30f) * Mathf.Deg2Rad, "°"));
					break;
			}
		}

		float speedUnit = metric ? 3.6f : 1.94384f;
		bool two = Flight.TwoSpeeds && !Flight.IsShipNow;
		void SpeedField(bool climb)
		{
			string name = climb ? "clb" : "spd";
			if (Flight.UseMach) Field(name, Flight.GetSpeed(climb, true).ToString("F2", CultureInfo.InvariantCulture), v => { Flight.SetSpeed(climb, true, v); if (Flight.Navigating) Flight.Vnav = false; }, "Mach");
			else Field(name, (Flight.GetSpeed(climb, false) * speedUnit).ToString("F0"), v => { Flight.SetSpeed(climb, false, v / speedUnit); if (Flight.Navigating) Flight.Vnav = false; }, metric ? "km/h" : "kt");
		}
		// Off, the speed hold still works as an autothrottle.
		bool idle = !on && !Flight.AutoThrottle;
		bool choose = !landing || Flight.BeforeApproach;
		Row("SPD", choose, () =>
		{
			GUI.enabled = choose && !idle;
			if (!two) SpeedField(false);
			if (GUILayout.Button(Flight.UseMach ? metric ? "km/h" : "kt" : "Mach")) { Leave(false); Flight.UseMach = !Flight.UseMach; }
			GUI.enabled = !landing;
			if (GUILayout.Button("HOLD", Style(Flight.SpeedOn))) Flight.ToggleSpeed();
			GUI.enabled = on && !landing;
			if (!Flight.IsShipNow && GUILayout.Button("CLB/CRZ", Style(two))) { Leave(false); Flight.TwoSpeeds = !two; }
		});
		if (two)
		{
			Row(Flight.Climbing && on ? "> CLB" : "CLB", on && choose, () => SpeedField(true));
			Row(!Flight.Climbing && on ? "> CRZ" : "CRZ", on && choose, () => SpeedField(false));
		}
		Row("HDG", on && !landing, () =>
		{
			// During a hold, the hold decides the heading.
			if (RouteMap.Hold != null) GUILayout.Label(Degrees(Flight.Track) + " °", GUILayout.Width(125f));
			else Field("hdg", Degrees(Flight.Heading), v => Flight.Heading = v * Mathf.Deg2Rad, "°");
			if (!Flight.IsShipNow)
			{
				GUI.enabled = plane;
				if (GUILayout.Button("HOLD", Style(on && Flight.HeadingOn))) Flight.ToggleHeading();
				GUI.enabled = on && !landing;
			}
			if (GUILayout.Button("NAV", Style(Flight.Navigating))) Flight.ToggleNav();
		});
		if (on && Flight.IsShipNow) return;
		if (Flight.HasNozzles) Row("NOZZLES", !landing, () =>
		{
			if (GUILayout.Button("AUTO", Style(!Nozzles.ByHand))) Nozzles.ByHand = false;
			if (GUILayout.Button("BY HAND", Style(Nozzles.ByHand)) && !Nozzles.Flying) Nozzles.ByHand = true;
		});
		Row("BANK LIMIT", true, () => Field("bank", Plugin.MaxBank.Value.ToString("F0"), v => Plugin.MaxBank.Value = v, "°"));
		Row("GCAS", true, () =>
		{
			if (GUILayout.Button(Plugin.Guard.Value ? "ON" : "OFF", Style(Plugin.Guard.Value))) Plugin.Guard.Value = !Plugin.Guard.Value;
		});
		Row("FORMATION", true, () =>
		{
			if (GUILayout.Button("JOIN", Style(Flight.InFormation))) Flight.ToggleFormation();
			GUI.enabled = Flight.InFormation;
			if (GUILayout.Button("NEXT LEADER")) Flight.Join(true);
		});
		if (shownFormation)
		{
			Row("SHAPE", true, () =>
			{
				ShapeButton("WEDGE", FormationShape.Wedge);
				ShapeButton("COLUMN", FormationShape.Column);
				ShapeButton("LINE", FormationShape.Line);
			});
			Row("SPACING", true, () =>
			{
				Field("spacing", (Plugin.Spacing.Value * (metric ? 1f : 3.28084f)).ToString("F0"), v => Plugin.Spacing.Value = v / (metric ? 1f : 3.28084f), metric ? "m" : "ft");
				GUI.enabled = Plugin.Shape.Value != FormationShape.Column;
				SideButton("LEFT", TurnDirection.Left);
				SideButton("RIGHT", TurnDirection.Right);
			});
		}
		Row("AUTOLAND", true, () =>
		{
			if (GUILayout.Button("LAND", Style(Flight.OnRunway)))
			{
				if (Flight.OnRunway) Flight.CancelTask();
				else Flight.Land();
			}
			if (Flight.CanHover && GUILayout.Button("VERTICAL", Style(Flight.OnPad)))
			{
				if (Flight.OnPad) Flight.CancelTask();
				else Flight.LandVertically();
			}
			GUI.enabled = autoland;
			if (GUILayout.Button("NEXT"))
			{
				if (Flight.OnPad) Flight.LandVertically(true);
				else Flight.Land(true);
			}
		});
		// Only while it can still choose.
		if (shownRecovery) Row("CARRIER", Flight.BeforeApproach, () =>
		{
			RecoveryButton("CASE I", CarrierLanding.CaseI);
			RecoveryButton("CASE III", CarrierLanding.CaseIII);
		});
	}

	private static void RecoveryButton(string label, CarrierLanding way)
	{
		if (GUILayout.Button(label, Style(Plugin.Recovery.Value == way))) Flight.Recover(way);
	}

	private static void ShapeButton(string label, FormationShape shape)
	{
		if (GUILayout.Button(label, Style(Plugin.Shape.Value == shape))) Plugin.Shape.Value = shape;
	}

	private static void SideButton(string label, TurnDirection side)
	{
		if (GUILayout.Button(label, Style(Plugin.FormationSide.Value == side))) Plugin.FormationSide.Value = side;
	}

	private static void Row(string label, bool enabled, Action contents)
	{
		GUI.enabled = enabled;
		GUILayout.BeginHorizontal();
		GUILayout.Label(label, GUILayout.Width(80f));
		contents();
		GUILayout.EndHorizontal();
		GUI.enabled = true;
	}

	private static void ModeButton(string label, VerticalMode mode)
	{
		if (GUILayout.Button(label, Style(Flight.Vertical.Mode == mode && (!Flight.On || Flight.AltitudeOn)))) Flight.Select(mode);
	}

	private static GUIStyle Style(bool lit)
	{
		if (!lit) return GUI.skin.button;
		var style = new GUIStyle(GUI.skin.button) { fontStyle = FontStyle.Bold };
		style.normal.textColor = style.hover.textColor = Color.green;
		return style;
	}

	private static void Field(string name, string current, Action<float> set, string unit, float width = 75f, float unitWidth = 45f)
	{
		GUI.SetNextControlName(name);
		string text = GUILayout.TextField(editing == name ? buffer : current, 8, GUILayout.Width(width));
		GUILayout.Label(unit, GUILayout.Width(unitWidth));
		if (GUI.GetNameOfFocusedControl() != name) return;
		if (editing != name)
		{
			if (!GUI.enabled) return;
			Apply();
			editing = name;
			buffer = "";
			apply = set;
		}
		else buffer = new string(text.Where(c => char.IsDigit(c) || c is '.' or '-').ToArray());
	}

	private static void Apply()
	{
		if (editing != null && float.TryParse(buffer, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) && Mathf.Abs(value) < 1e6f) apply(value);
		editing = null;
	}

	private static void Leave(bool keep)
	{
		if (keep) Apply();
		editing = null;
		GUI.FocusControl(null);
	}

	private static void Cancel() => editing = null;
}
