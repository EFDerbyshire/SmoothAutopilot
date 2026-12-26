using System.Linq;
using UnityEngine;

namespace SmoothAutopilot;

// Finds a leader for `FormationLaw` and reads what it needs from the game. Flight steers.
internal static class Wingman
{
	internal static readonly FormationLaw Law = new();
	internal static bool On => leader is not null;

	private static Aircraft leader;
	private static float floor, nextCheck, speedBefore, gaining, losing;

	internal static string Status
	{
		get
		{
			string shape = Plugin.Shape.Value switch
			{
				FormationShape.Column => "column",
				FormationShape.Line => $"line, {Side}",
				_ => $"wedge, {Side}",
			};
			string state = Law.Off < 0.5f * Plugin.Spacing.Value ? "in position" : $"{(losing > 5f ? "too fast to follow" : "rejoining")}, {UnitConverter.DistanceReading(Law.Off)}";
			return $"FORM {(leader == null ? "" : leader.unitName)}, {shape}, {state}";
		}
	}

	private static string Side => Plugin.FormationSide.Value == TurnDirection.Right ? "right" : "left";

	// `next` picks the next nearest leader. Otherwise the one selected on the map, or the nearest. Returns what is wrong, or null.
	internal static string Join(Aircraft a, bool next)
	{
		float slowest = Nozzles.Slowest(a);
		var here = a.transform.position;
		var others = a.NetworkHQ == null ? new() : a.NetworkHQ.GetActiveAircraft(false).Where(o => o != null && o != a && !o.disabled && o.radarAlt > 30f && o.GetComponent("ShipPartBridge") == null)
			.OrderBy(o => (o.transform.position - here).sqrMagnitude).ToList();
		if (others.Count == 0) return "No friendly aircraft in the air";
		var icons = SceneSingleton<DynamicMap>.i == null ? null : SceneSingleton<DynamicMap>.i.selectedIcons;
		var chosen = next || icons == null ? null : icons.OfType<UnitMapIcon>().Select(icon => icon.unit as Aircraft).FirstOrDefault(o => o != null && others.Contains(o));
		if (chosen == null)
		{
			var able = others.Where(o => o.speed > slowest).ToList();
			chosen = able.Count == 0 ? others[0] : able[next && leader != null ? (able.IndexOf(leader) + 1) % able.Count : 0];
		}
		if (chosen.speed < slowest) return TooSlow(chosen, slowest);
		leader = chosen;
		nextCheck = gaining = losing = 0f;
		speedBefore = a.speed;
		Plugin.Log.LogInfo($"Formation: following {leader.unitName} at {leader.speed:F0} m/s, {Vector3.Distance(leader.transform.position, here):F0} m away, slowest {slowest:F0} m/s");
		return null;
	}

	internal static void Stop() => leader = null;

	internal static string Name => leader.unitName;

	private static string TooSlow(Aircraft other, float slowest) => $"{other.unitName} is too slow to follow: {UnitConverter.SpeedReading(other.speed)}, you need {UnitConverter.SpeedReading(slowest)}";

	// Returns why it can't go on, or null.
	internal static string Step(Aircraft a, FlightState now, in Authority authority, float maxBank, float dt, out (float pitch, float roll, float yaw) stick)
	{
		stick = default;
		if (leader == null || leader.disabled) return "the leader is gone";
		if (leader.radarAlt < (Nozzles.Flying ? 25f : 150f) && leader.gearState == LandingGear.GearState.LockedExtended) return "the leader is landing";
		float slowest = Nozzles.Slowest(a);
		if (leader.speed < slowest && Law.Ahead > Mathf.Max(300f, 2f * Plugin.Spacing.Value)) return TooSlow(leader, slowest);

		// Against the ground, because wind moves both the same way.
		var velocity = a.rb.linearVelocity;
		now.Speed = velocity.magnitude;
		// Falls behind without getting any faster: this is all it can do.
		gaining += ((now.Speed - speedBefore) / dt - gaining) * dt / 2f;
		speedBefore = now.Speed;
		bool behind = Law.Ahead < -2f * Plugin.Spacing.Value && leader.rb.linearVelocity.magnitude > now.Speed + 1f;
		losing = !behind ? 0f : Mathf.Abs(gaining) < 0.3f ? losing + dt : losing;
		Vector3 me = a.GlobalPosition().AsVector3(), place = leader.GlobalPosition().AsVector3();
		nextCheck -= dt;
		if (nextCheck <= 0f)
		{
			nextCheck = 0.5f;
			// The next 8 seconds, also to both sides, because a turning leader leads it there.
			floor = float.MinValue;
			for (int side = -60; side <= 60; side += 30)
			{
				var way = Quaternion.Euler(0f, side, 0f) * velocity;
				for (float t = 0f; t <= 8f; t += 0.5f) floor = Mathf.Max(floor, Ground.Height(new Vector2(me.x + t * way.x, me.z + t * way.z)) + (Nozzles.Flying ? 25f : 60f));
			}
		}
		var slot = FormationLaw.Slot(Plugin.Shape.Value, Plugin.FormationSide.Value == TurnDirection.Right, Plugin.Spacing.Value);
		stick = Law.Step(now, authority, me, place, leader.rb.linearVelocity, slot, floor, slowest, 1000f, maxBank, dt, new Vector3(leader.transform.forward.x, 0f, leader.transform.forward.z).normalized);
		return null;
	}
}
