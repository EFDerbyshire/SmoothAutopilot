using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace SmoothAutopilot;

// A point of the route. Zero means it has no altitude (metres) or speed (m/s) of its own.
internal class Waypoint
{
	internal readonly float x, z;
	internal float Altitude, Speed;

	internal Waypoint(GlobalPosition at) => (x, z) = (at.x, at.z);
}

// The route on the big map: right-click starts a new one, Shift + right-click adds a point, the hold key ends it in a hold.
[HarmonyPatch(typeof(DynamicMap))]
internal static class RouteMap
{
	internal static readonly List<Waypoint> Points = new();
	private static readonly List<Vector2> corners = new();
	private static readonly List<GameObject> lines = new();
	private static readonly List<GameObject> markers = new();
	private static Aircraft owner;

	// Flown after the last point of the route: until the vehicle gets there, that point is the hold's fix.
	private static Hold hold;
	internal static bool Holding;
	internal static Hold Hold
	{
		get => hold;
		set
		{
			hold = value;
			Holding = false;
		}
	}

	internal static string HoldText
	{
		get
		{
			int inbound = (int)Mathf.Repeat(Mathf.Round(hold.Inbound * Mathf.Rad2Deg), 360f);
			return $"HOLD, in {inbound:000}, out {(inbound + 180) % 360:000}, {(Plugin.HoldTurns.Value == TurnDirection.Right ? "right" : "left")} turns, {Plugin.HoldMinutes.Value.ToString("0.##", CultureInfo.InvariantCulture)} min leg";
		}
	}

	internal static void RemoveFirst() => Points.RemoveAt(0);

	// A route belongs to one vehicle, not to the next one the player spawns.
	internal static void CheckOwner()
	{
		GameManager.GetLocalAircraft(out var current);
		if (current == owner) return;
		owner = current;
		Points.Clear();
		Hold = null;
	}

	private static Hold NewHold(GlobalPosition fix, float inbound)
	{
		if (hold != null && !Holding && Points.Count > 0) Points.RemoveAt(Points.Count - 1);
		return Hold = new Hold { Fix = new Vector2(fix.x, fix.z), Inbound = Mathf.Round(inbound * Mathf.Rad2Deg) * Mathf.Deg2Rad };
	}

	internal static void RemoveHold()
	{
		if (!Holding && Points.Count > 0) Points.RemoveAt(Points.Count - 1);
		Hold = null;
	}

	internal static void HoldAt(GlobalPosition fix, float inbound)
	{
		NewHold(fix, inbound);
		Holding = true;
		Plugin.Say(HoldText);
	}

	// Ends the route in a hold. Until the player changes it, the inbound heading is the one the vehicle arrives on.
	internal static void HoldAtCursor()
	{
		if (owner == null || !SceneSingleton<DynamicMap>.i.TryGetCursorCoordinates(out var fix)) return;
		var added = NewHold(fix, 0f);
		var from = Points.Count > 0 ? Points[Points.Count - 1] : new Waypoint(owner.GlobalPosition());
		added.Inbound = Mathf.Round(Mathf.Atan2(fix.x - from.x, fix.z - from.z) * Mathf.Rad2Deg) * Mathf.Deg2Rad;
		Points.Add(new Waypoint(fix));
		OldAutopilot.ClearRoute();
		if (Flight.On) Flight.FollowRoute();
		Plugin.Say(HoldText);
	}

	[HarmonyPatch(nameof(DynamicMap.MapControls)), HarmonyPostfix, HarmonyPriority(Priority.Last)]
	private static void Click(DynamicMap __instance)
	{
		if (!DynamicMap.mapMaximized || !Input.GetMouseButtonDown(1) || owner == null || Panel.UnderMouse) return;
		// With one of your own units selected, the game uses this click to send it somewhere.
		if (__instance.selectedIcons.Count > 0 && __instance.selectedIcons[0] is UnitMapIcon icon && icon.unit != null && icon.unit != owner
			&& icon.unit is ICommandable && DynamicMap.GetFactionMode(icon.unit.NetworkHQ) == FactionMode.Friendly) return;
		if (!__instance.TryGetCursorCoordinates(out var position)) return;

		if (!Input.GetKey(KeyCode.LeftShift) && !Input.GetKey(KeyCode.RightShift))
		{
			Points.Clear();
			Hold = null;
		}
		// A hold stays at the end of the route.
		if (hold != null && !Holding && Points.Count > 0) Points.Insert(Points.Count - 1, new Waypoint(position));
		else Points.Add(new Waypoint(position));
		OldAutopilot.ClearRoute();
		if (Flight.On) Flight.FollowRoute();
	}

	[HarmonyPatch(nameof(DynamicMap.UpdateMap)), HarmonyPostfix]
	private static void Draw(DynamicMap __instance)
	{
		if (owner == null)
		{
			Points.Clear();
			Hold = null;
		}
		corners.Clear();
		if (Flight.Landing) corners.AddRange(Flight.OnPad ? PadLanding.Path() : Autoland.Path());
		else corners.AddRange(Points.Select(p => new Vector2(p.x, p.z)));
		if (hold != null)
		{
			hold.RightTurns = Plugin.HoldTurns.Value == TurnDirection.Right;
			var (radius, leg) = Flight.HoldSize(owner);
			corners.AddRange(hold.Outline(radius, leg));
		}
		Fill(lines, corners.Count, __instance.mapWaypointVector, __instance);
		Fill(markers, Flight.Landing ? 0 : Points.Count, __instance.mapWaypoint, __instance);
		if (corners.Count == 0) return;

		float scale = 1f / __instance.mapImage.transform.localScale.x;
		Vector3 OnMap(Vector2 p) => new Vector3(p.x, p.y, 0f) * __instance.mapDisplayFactor;
		var here = owner.GlobalPosition();
		var from = Flight.Landing || Points.Count > 0 ? OnMap(new Vector2(here.x, here.z)) : OnMap(corners[0]);
		for (int i = 0; i < corners.Count; i++)
		{
			var to = OnMap(corners[i]);
			var line = lines[i].transform;
			line.localPosition = to;
			line.localEulerAngles = new Vector3(0f, 0f, 180f - Mathf.Atan2(to.x - from.x, to.y - from.y) * Mathf.Rad2Deg);
			line.localScale = new Vector3(4f * scale, Vector3.Distance(from, to), 4f * scale);
			if (i < markers.Count)
			{
				markers[i].transform.localPosition = to;
				markers[i].transform.localScale = Vector3.one * scale;
			}
			from = to;
		}
	}

	private static void Fill(List<GameObject> objects, int count, GameObject prefab, DynamicMap map)
	{
		// The game destroys these along with the map.
		objects.RemoveAll(o => o == null);
		while (objects.Count > count)
		{
			Object.Destroy(objects[objects.Count - 1]);
			objects.RemoveAt(objects.Count - 1);
		}
		while (objects.Count < count)
		{
			var o = Object.Instantiate(prefab, map.mapImage.transform);
			if (o.TryGetComponent(out Image image)) image.color = Color.green;
			objects.Add(o);
		}
	}
}
