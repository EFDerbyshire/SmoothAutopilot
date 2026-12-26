using System.Linq;
using UnityEngine;

namespace SmoothAutopilot;

// Reads what `HeloLaw` needs from a helicopter or a plane whose wings tilt, and works its controls.
internal static class Helicopter
{
	internal static readonly HeloLaw Law = new();

	private static Aircraft aircraft;
	private static HeloControlsFilter.HeloFlyByWire wire;
	private static RotorShaft[] shafts = { };
	private static CompoundHeloController fans;
	private static TiltWingController wings;
	private static ConstantSpeedProp[] props = { };
	private static AeroPart[] panels = { };

	// Speed from which it slows down for a landing, and with which `PadLaw` plans its way in.
	internal const float Pace = 40f;

	// The game takes the parts of a flying aircraft out of its hierarchy, so it has to look in each of them.
	internal static T[] Find<T>(Aircraft a) where T : Component =>
		a.GetComponentsInChildren<T>(true).Concat(a.partLookup.Where(p => p != null).SelectMany(p => p.GetComponentsInChildren<T>(true))).Distinct().ToArray();

	internal static bool Is(Aircraft a)
	{
		// Looks again while something is missing, because it may still be loading.
		if (a != aircraft || wire == null && a.pilots[0].pilotType is Pilot.PilotType.Helo or Pilot.PilotType.Tiltwing)
		{
			aircraft = a;
			wire = a.pilots[0].pilotType is Pilot.PilotType.Helo or Pilot.PilotType.Tiltwing && a.GetControlsFilter() is HeloControlsFilter { heloFlyByWire: { Enabled: true } found } ? found : null;
			shafts = Find<RotorShaft>(a);
			fans = Find<CompoundHeloController>(a).FirstOrDefault();
			wings = Find<TiltWingController>(a).FirstOrDefault();
			props = wings != null ? Find<ConstantSpeedProp>(a) : new ConstantSpeedProp[0];
			// The game doesn't say which parts turn with the wings, only their names do.
			panels = wings != null ? Find<AeroPart>(a).Where(p => p.WingArea > 0f && (p.name.StartsWith("wing") || p.name.StartsWith("flap"))).ToArray() : new AeroPart[0];
			if (shafts.Length == 0 && props.Length == 0) wire = null;
			if (wire != null) Plugin.Log.LogInfo($"Rotors: {shafts.Length} shafts, {props.Length} props, fans {fans != null}, tilting wings {Tilts}, {a.GetMass():F0} kg");
			if (wire != null && Tilts) Plugin.Log.LogInfo($"Tilting wings: {Area:F0} m2, {props.Length} rotors, {a.GetMass():F0} kg, wings carry it from {Carried:F0} m/s");
		}
		return wire != null;
	}

	internal static bool Tilts => wings != null;
	private static float Area => panels.Where(p => p != null && !p.IsDetached()).Sum(p => p.WingArea);
	// Above this speed the wings alone hold it up, with some to spare.
	private static float Carried => 1.1f * Mathf.Sqrt(2f * aircraft.GetMass() * Laws.G * 1.15f / (Mathf.Max(aircraft.airDensity, 0.3f) * Mathf.Max(Area, 10f) * 1.3f));

	// Between flying on its rotors and on its wings, a heavy tiltwing can't hold a speed for long. Picks the nearer end.
	internal static float Settle(float speed)
	{
		if (!Tilts || speed <= Slow) return speed;
		float carried = Mathf.Max(Carried + aircraft.GetWindVelocity().magnitude, Slow);
		return speed >= carried ? speed : speed - Slow < carried - speed ? Slow : carried;
	}
	private const float Slow = 45f;

	internal static Authority Authority => new() { PitchRate = Mathf.Min(wire.maxAngularVel.x, wire.gLimit * Laws.G / Mathf.Max(aircraft.speed, 10f)), RollRate = wire.maxAngularVel.z };

	private static Rotors Read()
	{
		var r = ReadRotors();
		if (!Tilts) return r;
		float mass = Mathf.Max(aircraft.GetMass(), 1f), air = (aircraft.rb.linearVelocity - aircraft.GetWindVelocity()).sqrMagnitude;
		var working = props.Where(p => p != null).ToArray();
		r.Tilts = true;
		r.Spin = 1f;
		r.Wing = wings.GetWingAngle() * Mathf.Deg2Rad;
		r.Thrust = working.Sum(p => p.GetThrust()) / mass;
		r.Share = working.Length > 0 ? working.Average(p => p.GetAoA() / Mathf.Max(p.targetAOA, 1f)) : 0f;
		r.Lift = 0.5f * aircraft.airDensity * air * Area * 4.71f / mass;
		return r;
	}

	private static Rotors ReadRotors() => new()
	{
		PitchRate = Authority.PitchRate, YawRate = wire.maxAngularVel.y, RollRate = wire.maxAngularVel.z,
		Spin = shafts.Where(s => s != null).Select(s => s.GetRPMRatio()).DefaultIfEmpty(0f).Min(), Sink = shafts.Where(s => s != null).Select(s => s.VRSThreshold).DefaultIfEmpty(4f).Min(),
		Fans = fans != null,
		// Its error is in degrees, times 0.1.
		Vane = wire.yawWeathervaneStrength * 0.1f * Mathf.Rad2Deg * Mathf.InverseLerp(wire.yawWeathervaneMinSpeed, wire.yawWeathervaneMaxSpeed, aircraft.speed),
	};

	// Returns the throttle, which is the collective.
	internal static float Fly(in FlightState now, Vector3 wanted, Vector3 push, float heading, float dt)
	{
		var velocity = aircraft.rb.linearVelocity;
		var nose = aircraft.cockpit.xform.forward;
		var input = aircraft.GetInputs();
		var (pitch, roll, yaw) = Law.Step(now, Read(), input.throttle, velocity, wanted, push, velocity - aircraft.GetWindVelocity(), Mathf.Atan2(nose.x, nose.z), heading, dt);
		input.pitch = -pitch;
		input.roll = roll;
		input.yaw = yaw;
		if (fans != null)
		{
			// The game's own assistant works the same fans.
			fans.enabled = false;
			input.customAxis1 = Law.Fan > 0f ? 0.53f + 0.47f * Law.Fan : Law.Fan < 0f ? 0.47f + 0.47f * Law.Fan : 0.5f;
		}
		if (Tilts)
		{
			// The game's own assistant tilts them too.
			wings.autoTilt = false;
			var (back, ahead) = wings.GetAngleLimits();
			input.customAxis1 = Mathf.InverseLerp(back, ahead, Law.Wing * Mathf.Rad2Deg);
		}
		return Law.Collective;
	}

	internal static void Release()
	{
		if (aircraft == null) return;
		if (Tilts) wings.autoTilt = aircraft.flightAssist;
		if (fans == null) return;
		fans.enabled = aircraft.flightAssist;
		if (!aircraft.flightAssist) aircraft.GetInputs().customAxis1 = 0.5f;
	}
}
