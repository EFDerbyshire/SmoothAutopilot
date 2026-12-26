using System.Linq;
using UnityEngine;

namespace SmoothAutopilot;

// Finds a helipad, or a runway where there is none, for `PadLaw` and reads what it needs from the game. Flight steers.
internal static class PadLanding
{
	internal static PadLaw Law { get; private set; }
	internal static bool On => Law != null;

	private static Aircraft aircraft;
	private static Airbase airbase;
	private static Airbase.VerticalLandingPoint pad;
	private static Airbase.Runway.RunwayUsage runway;
	private static Unit ship;
	private static LandingGear[] gear = { };
	private static PadPhase shown;
	private static int choice;
	private static bool blocked;
	private static float floor, nextCheck;

	private static Vector3 Spot
	{
		get
		{
			if (pad != null) return pad.point.GlobalPosition().AsVector3();
			var touchdown = runway.GetTouchdownPoint().AsVector3();
			// On a short deck, that is right at its edge.
			return runway.Runway.Length > 500f ? touchdown : touchdown + Mathf.Min(0.5f * runway.Runway.Length, 60f) * runway.GetDirection().normalized;
		}
	}
	private static bool Gone => airbase == null || airbase.disabled || (pad != null ? pad.point == null || !pad.IsAvailable() : runway.Runway.Start == null);

	internal static float SafeAltitude => Gone ? 0f : Spot.y + aircraft.definition.spawnOffset.y + 30f;

	// Height for the wings to fly at, as the game measures it.
	internal static float Altitude => Spot.y + aircraft.definition.spawnOffset.y + Law.Height;

	internal static string Name
	{
		get
		{
			string place = ship != null ? ship.unitName : airbase.SavedAirbase?.DisplayName;
			return string.IsNullOrEmpty(place) ? "the nearest airbase" : place;
		}
	}

	internal static string Status
	{
		get
		{
			if (Gone) return "VERT";
			string phase = Law.Phase switch
			{
				PadPhase.Transit => "flying to the approach",
				PadPhase.Approach => "approach",
				PadPhase.Beside => blocked ? "alongside, waiting for the pad" : "alongside, matching its speed",
				PadPhase.Above => blocked ? "waiting, something is in the way" : "above it",
				_ => "going down",
			};
			return $"VERT {Name}, {phase}, {UnitConverter.DistanceReading(Vector3.Distance(aircraft.GlobalPosition().AsVector3(), Spot))}";
		}
	}

	// `next` picks the next nearest place instead of the nearest one. Returns what is wrong, or null.
	internal static string Start(Aircraft a, float maxBank, bool next)
	{
		if (!Nozzles.CanHover(a)) return "This aircraft can't land vertically";
		float most = 1f;
		if (!Helicopter.Is(a))
		{
			var jets = Nozzles.Read();
			most = 0.95f * jets.MaxThrust * (1f + jets.Fan) / Laws.G;
		}
		if (most < 1f) return $"Too heavy to hover by {UnitConverter.WeightReading((1f - most) * a.GetMass())}: use a normal landing";
		int wanted = next && On ? choice + 1 : 0;
		var query = new RunwayQuery { RunwayType = RunwayQueryType.Landing, MinSize = a.definition.length, TailHook = a.weaponManager.HasTailHook() };
		var here = a.transform.position;
		var bases = a.NetworkHQ == null ? new() : a.NetworkHQ.GetAirbases().Where(b => b != null && !b.disabled)
			.Select(b => (b, pad: b.verticalLandingPoints.Where(p => p.point != null && p.IsAvailable() && p.IsSuitable(query) && !p.IsOccupied(a) && Open(p)).OrderBy(p => (p.point.position - here).sqrMagnitude).FirstOrDefault()))
			.Select(x => (x.b, x.pad, strip: x.pad == null ? x.b.RequestLanding(a, query) : null)).Where(x => x.pad != null || x.strip.HasValue)
			.OrderBy(x => ((x.pad != null ? x.pad.point.position : x.b.center.position) - here).sqrMagnitude).ToList();
		if (bases.Count == 0) return "No friendly place to land on";
		aircraft = a;
		choice = wanted % bases.Count;
		(airbase, pad, _) = bases[choice];
		runway = bases[choice].strip.GetValueOrDefault();
		ship = airbase.TryGetAttachedUnit(out var unit) && unit != null && unit.rb != null ? unit : null;
		gear = Helicopter.Is(a) ? Helicopter.Find<LandingGear>(a) : a.GetComponentsInChildren<LandingGear>();
		Law = new PadLaw(Nozzles.FlyingSpeed(a), maxBank, a.GlobalPosition().AsVector3() - Spot, ship == null ? null : ShipCourse);
		shown = PadPhase.Transit;
		blocked = false;
		floor = nextCheck = 0f;
		Plugin.Log.LogInfo($"Vertical landing: {Name}, {(pad != null ? $"pad of {pad.size:F0} m" : "runway")}{(ship != null ? ", on a ship" : "")}, {Vector3.Distance(here, pad != null ? pad.point.position : airbase.center.position):F0} m away, {a.GetMass():F0} kg{(Helicopter.Is(a) ? "" : $", {1f / most:P0} of its thrust to hover")}");
		return null;
	}

	internal static void Stop() => Law = null;

	// Not under a roof.
	private static bool Open(Airbase.VerticalLandingPoint p)
	{
		var at = p.point.GlobalPosition();
		return Ground.Height(new Vector2(at.x, at.z)) < at.y + 3f;
	}

	private static float ShipCourse => Mathf.Atan2(ship.transform.forward.x, ship.transform.forward.z);

	// Returns false once there is nothing left to land on.
	internal static bool Step(float cruise, float dt)
	{
		if (Gone)
		{
			Plugin.Say("Vertical landing <b>off</b>: the landing place is gone");
			return false;
		}
		if (ship != null) Law.Turn(ShipCourse);
		var spot = Spot;
		var velocity = aircraft.rb.linearVelocity;
		var from = aircraft.GlobalPosition().AsVector3() - spot - aircraft.definition.spawnOffset.y * Vector3.up;
		nextCheck -= dt;
		if (nextCheck <= 0f)
		{
			nextCheck = 0.5f;
			float size = pad != null ? pad.size : 40f;
			blocked = aircraft.NetworkHQ.GetActiveAircraft(false).Any(o => o != null && o != aircraft && o.radarAlt < 3f && Vector3.Distance(o.GlobalPosition().AsVector3(), spot) < 0.5f * size);
			// Until it lines up, because the ship may only take shape up close.
			if (ship != null && (Law.Phase == PadPhase.Transit || Law.Beside == 0f))
			{
				float before = Law.Beside, sin = Mathf.Sin(ShipCourse), cos = Mathf.Cos(ShipCourse), along = ship.transform.InverseTransformPoint(new GlobalPosition(spot.x, spot.y, spot.z).ToLocalPosition()).z;
				(Law.Bow, Law.Stern) = (0.5f * ship.definition.length - along, 0.5f * ship.definition.length + along);
				float side = from.x * cos - from.z * sin;
				Law.Beside = PadLaw.Alongside(before == 0f || Mathf.Abs(side) > 500f ? side : before, aircraft.definition.width,
					(right, ahead) => Ground.Height(new Vector2(spot.x + right * cos + ahead * sin, spot.z - right * sin + ahead * cos)) - spot.y);
				if (Mathf.Abs(Law.Beside - before) > 5f) Plugin.Log.LogInfo($"Vertical landing: comes alongside {Mathf.Abs(Law.Beside):F0} m to the {(Law.Beside > 0f ? "right" : "left")}");
			}
			floor = PadLaw.Floor(from, velocity, Law.Phase, point => Ground.Height(new Vector2(spot.x, spot.z) + point) - spot.y);
		}
		bool contact = gear.Any(g => g != null && g.WeightOnWheel(0f)), cut = Law.Cut;
		Law.Step(from, velocity, ship == null ? Vector3.zero : ship.rb.GetPointVelocity(new GlobalPosition(spot.x + Law.Aim.x, spot.y, spot.z + Law.Aim.z).ToLocalPosition()), cruise, floor, contact, blocked, dt);
		if (Law.Gear && aircraft.gearState == LandingGear.GearState.LockedRetracted) aircraft.SetGear(true);
		if (Law.Cut && !cut) Plugin.Log.LogInfo($"Vertical landing: wheels touch at {from}, sinking {-velocity.y:F1} m/s, throttle {aircraft.GetInputs().throttle:F2}, wheels {string.Join(" ", gear.Select(g => g != null && g.WeightOnWheel(0f) ? "on" : "off"))}");
		if (Law.Phase != shown)
		{
			shown = Law.Phase;
			Plugin.Log.LogInfo($"Vertical landing: {shown} at {from}, {velocity.magnitude:F0} m/s, climbing {velocity.y:F1} m/s, throttle {aircraft.GetInputs().throttle:F2}{(Helicopter.Is(aircraft) ? "" : $", nozzles {Nozzles.Angle:F0}, load {Nozzles.Law.Load:F2}")}");
		}
		return true;
	}

	// For the map.
	internal static System.Collections.Generic.IEnumerable<Vector2> Path()
	{
		if (Gone) yield break;
		var spot = Spot;
		if (ship != null ? Law.Phase < PadPhase.Above : Law.Phase == PadPhase.Transit) yield return new Vector2(spot.x + Law.GatePoint.x, spot.z + Law.GatePoint.z);
		yield return new Vector2(spot.x, spot.z);
	}
}
