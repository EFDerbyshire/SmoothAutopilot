using System.Linq;
using UnityEngine;

namespace SmoothAutopilot;

// The nozzles of vertical landing jets. Reads what `SlowLaw` needs from the game's two nozzle systems, and moves them.
internal static class Nozzles
{
	internal static readonly SlowLaw Law = new();
	// The player has moved them: leave them alone until the autopilot is switched on again.
	internal static bool ByHand;
	// Whether the plane hangs on them now instead of flying on its wings.
	internal static bool Flying { get; private set; }
	internal static float Angle => ducts != null ? ducts.angle : swivel.GetNozzleAngle();

	private static Aircraft aircraft;
	private static DuctedThrustSystem ducts;
	private static SwivelDuctSystem swivel;
	private static float fan;

	internal static bool Has(Aircraft a)
	{
		if (a != aircraft)
		{
			aircraft = a;
			Flying = false;
			fan = -1f;
			ducts = a.GetComponentInChildren<DuctedThrustSystem>();
			swivel = a.GetComponentInChildren<SwivelDuctSystem>();
		}
		return ducts != null || swivel != null;
	}

	// The speed at which the wings only just carry the plane, for its weight now.
	internal static float FlyingSpeed(Aircraft a) => Helicopter.Is(a) ? Helicopter.Pace : Mathf.Sqrt(Mathf.Clamp(a.GetMass() / a.definition.aircraftInfo.maxWeight, 0.2f, 1f)) * a.GetAircraftParameters().landingSpeed;

	// The slowest it can fly in formation or level.
	internal static float Slowest(Aircraft a) => Helicopter.Is(a) ? 0f : Has(a) && !ByHand ? SlowLaw.Slowest(FlyingSpeed(a), Read()) : FlyingSpeed(a);

	// Helicopters always fly the way jets do on their nozzles.
	internal static bool CanHover(Aircraft a) => Has(a) || Helicopter.Is(a);

	internal static string Part => Helicopter.Is(aircraft) ? "fans" : "nozzles";

	// Decides between wings and nozzles. `able` is false when the autopilot doesn't have all the controls.
	internal static bool Choose(Aircraft a, float wanted, bool able, in FlightState now)
	{
		if (Helicopter.Is(a))
		{
			if (!Flying) Helicopter.Law.Reset();
			return Flying = true;
		}
		bool use = able && Has(a) && !ByHand && SlowLaw.Use(Flying, a.speed, wanted, FlyingSpeed(a), Angle);
		if (use == Flying) return use;
		Flying = use;
		if (use) Law.Reset(now);
		else Release();
		Plugin.Log.LogInfo($"Nozzles: {(use ? "take over" : "done")} at {a.speed:F0} m/s, wanted {wanted:F0}, wings carry it from {FlyingSpeed(a):F0}, slowest {Slowest(a):F0}, {a.GetMass():F0} kg, fan {fan:F2}");
		return use;
	}

	internal static void Stop()
	{
		if (Flying && aircraft != null && Helicopter.Is(aircraft)) Helicopter.Release();
		Flying = false;
	}

	internal static Jets Read()
	{
		float mass = Mathf.Max(aircraft.GetMass(), 1f);
		if (ducts != null)
		{
			// What the engines give at full spool now, which falls with height and speed.
			var engines = ducts.turbojets.Select(e => e.operable ? Share(e.GetThrustRatio(), e.thrustRatio) : 0f).Concat(ducts.turbofans.Select(e => e.operable ? Share(e.GetThrustRatio(), e.spoolRatio) : 0f)).ToList();
			float thrust = ducts.thrustAtAirspeed.Evaluate(aircraft.speed) / mass;
			return new Jets
			{
				Thrust = ducts.thrustRatio * thrust, MaxThrust = Mathf.Max((engines.Count > 0 ? engines.Average() : 1f) * thrust, 0.1f), Angle = ducts.angle,
				MinAngle = aircraft.speed < ducts.minSpeedForForward ? 45f : 0f, MaxAngle = ducts.swivelLimit,
			};
		}
		var lift = swivel.liftFans[0];
		var jet = lift.jet;
		if (fan < 0f && lift.fanCoMDist != 0f && lift.nozzleCoMDist != 0f)
		{
			fan = Mathf.Clamp(Mathf.Abs(lift.nozzleCoMDist / lift.fanCoMDist), 0.2f, 1.5f);
			Plugin.Log.LogInfo($"Nozzles: lift fan adds {fan:F2} of the thrust pointing down");
		}
		return new Jets
		{
			Thrust = jet.GetThrust() / mass, MaxThrust = Mathf.Max((jet.maxThrust - lift.parasiticLoss) * (jet.operable ? Share(jet.thrust / Mathf.Max(jet.maxThrust - jet.parasiticThrustLoss, 1f), jet.thrustRatio) : 0f) / mass, 0.1f),
			// The game works the fan out once it runs. Until then this is a guess.
			Angle = swivel.GetNozzleAngle(), MaxAngle = 90f, Fan = fan < 0f ? 0.8f : fan,
		};
	}

	private static float Share(float thrust, float spool) => spool > 0.05f ? thrust / spool : 1f;

	// Returns the throttle for it.
	internal static float Move(ControlInputs input)
	{
		TakeOver(aircraft);
		input.customAxis1 = Mathf.Clamp01(1f - Law.Angle / (ducts != null ? ducts.swivelLimit : 90f));
		float full = ducts != null ? 1f : swivel.liftFans[0].jet.throttleRemap.y;
		// Engines already give 7.5% at zero throttle. Not quite zero, because that opens the airbrakes.
		return Mathf.Clamp((Law.Power - 0.075f) * full, 0.01f, full);
	}

	// Both systems pick an angle by themselves until the player moves the nozzles. This makes them think that happened.
	internal static void TakeOver(Aircraft a)
	{
		if (!Has(a)) return;
		if (swivel != null) swivel.swivelDuctMode = SwivelDuctSystem.SwivelDuctMode.Manual;
		if (ducts != null) ducts.mode = DuctedThrustSystem.DuctedThrustMode.Manual;
	}

	private static void Release()
	{
		if (ByHand) return;
		if (swivel != null) swivel.swivelDuctMode = SwivelDuctSystem.SwivelDuctMode.Forward;
		if (ducts != null) ducts.mode = DuctedThrustSystem.DuctedThrustMode.Forward;
		aircraft.GetInputs().customAxis1 = 1f;
	}
}
