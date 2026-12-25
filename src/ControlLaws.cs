using System.Collections.Generic;
using UnityEngine;

namespace SmoothAutopilot;

// What the vehicle is doing now. Angles in radians. Nose up, right bank and right turn are positive.
internal struct FlightState
{
	internal float Speed, Altitude, ClimbRate, Pitch, Bank, PitchRate, RollRate, YawRate, Track;
}

// How much the vehicle responds to full stick or rudder: this replaces per-aircraft tuning.
internal struct Authority
{
	internal float PitchRate, RollRate;
	// Ships: turn rate change at full rudder, rad/s2.
	internal float Yaw;
}

internal static class Laws
{
	internal const float G = 9.81f;

	internal static float AngleError(float from, float to) => Mathf.DeltaAngle(from * Mathf.Rad2Deg, to * Mathf.Rad2Deg) * Mathf.Deg2Rad;

	// Turn rate that brings the track onto the target without passing it, given how hard the vehicle can change its turn rate.
	internal static float TurnRate(float error, float gain, float accel) =>
		Mathf.Sign(error) * Mathf.Min(gain * Mathf.Abs(error), Mathf.Sqrt(accel * Mathf.Abs(error)));

	// The game's fly-by-wire turns the stick into a pitch rate. This is that rate at full stick, from ControlsFilter.FlyByWire.Filter.
	internal static float StickPitchRate(float speed, float densityRatio, float gLimit, float cornerSpeed, float slowRate, float limiter)
	{
		float q = speed * speed * densityRatio / (cornerSpeed * cornerSpeed);
		float rate = gLimit * G / Mathf.Max(speed, cornerSpeed * 0.75f) * Mathf.Clamp(q, 0.3f, 1f);
		return Mathf.Max(Mathf.Lerp(slowRate, rate, limiter), 0.02f);
	}

	// Same for roll. How fast an airframe rolls per surface deflection isn't in the game's data, so `airframe` is a guess at the
	// corner speed; the bank loop tolerates it being about 3 times off.
	internal static float StickRollRate(float speed, float densityRatio, float cornerSpeed, float maxRollRate, float maxRollSpeed, float tightness, float airframe = 2f)
	{
		float q = speed * speed * densityRatio / (cornerSpeed * cornerSpeed);
		float direct = airframe * Mathf.Max(speed / cornerSpeed, 0.3f);
		float assisted = direct * tightness * maxRollRate * Mathf.Clamp(q / maxRollSpeed, 0.5f, 1f) / (1f + direct * tightness);
		return Mathf.Max(Mathf.Lerp(direct, assisted, 1f / Mathf.Max(q, 1f)), 0.1f);
	}
}

internal class PlaneLaw
{
	internal const float TurnGain = 0.15f;
	private const float ClimbAccel = 2.5f, PathGain = 0.5f, LagDamping = 0.6f, BankGain = 1.2f, MaxRollRate = 0.45f, BankSlew = 0.3f;

	private float climbCommand, bankCommand, alphaTrim, pathTrim, rollTrim;

	internal void Reset(in FlightState s)
	{
		climbCommand = s.ClimbRate;
		bankCommand = s.Bank;
		alphaTrim = s.Pitch - PathAngle(s);
		pathTrim = rollTrim = 0f;
	}

	private static float PathAngle(in FlightState s) => Mathf.Asin(Mathf.Clamp(s.ClimbRate / Mathf.Max(s.Speed, 1f), -1f, 1f));

	// The climb rate from which it can still level off at an altitude this far away.
	internal static float LevelOff(float error) =>
		Mathf.Sign(error) * Mathf.Min(0.12f * Mathf.Abs(error), Mathf.Sqrt(2f * 0.7f * ClimbAccel * Mathf.Abs(error)));

	// How many seconds longer levelling off takes, to 10 m from the altitude, than keeping this climb rate until there.
	internal static float LevelOffDelay(float rate)
	{
		const float a = 0.7f * ClimbAccel, soft = 2f * a / 0.12f;
		rate = Mathf.Max(rate, 1.5f);
		float last = Mathf.Min(rate, soft), start = rate < soft ? rate / 0.12f : rate * rate / (2f * a);
		return (rate - last) / a + Mathf.Log(last / 1.2f) / 0.12f - start / rate;
	}

	// Returns stick, nose up positive.
	internal float Altitude(in FlightState s, in Authority a, float target, float maxClimb, float maxDescent, float dt) =>
		Climb(s, a, Mathf.Clamp(LevelOff(target - s.Altitude), -maxDescent, maxClimb), dt);

	internal float PitchHold(in FlightState s, in Authority a, float pitch, float dt)
	{
		// Keeps the climb law ready to take over smoothly.
		climbCommand = s.ClimbRate;
		alphaTrim += (s.Pitch - PathAngle(s) - alphaTrim) * dt / 4f;
		return Stick(s, a, Mathf.Min(0.5f * (pitch - s.Pitch), 0.7f * Laws.G / Mathf.Max(s.Speed, 20f)));
	}

	internal float Climb(in FlightState s, in Authority a, float climb, float dt, float accel = ClimbAccel)
	{
		float speed = Mathf.Max(s.Speed, 20f), before = climbCommand;
		climbCommand = Mathf.MoveTowards(climbCommand, climb, accel * dt);

		float path = PathAngle(s), pathError = Mathf.Asin(Mathf.Clamp(climbCommand / speed, -1f, 1f)) - path;
		float alpha = s.Pitch - path;
		alphaTrim += (alpha - alphaTrim) * dt / 4f;
		pathTrim = Mathf.Clamp(pathTrim + 0.05f * pathError * dt, -0.03f, 0.03f);
		float pathRate = (climbCommand - before) / dt / speed + PathGain * pathError - LagDamping * (alpha - alphaTrim) + pathTrim;
		return Stick(s, a, pathRate);
	}

	internal static float Stick(in FlightState s, in Authority a, float pathRate, float push = 0.7f, float pull = 1.5f)
	{
		float speed = Mathf.Max(s.Speed, 20f);
		pathRate = Mathf.Clamp(pathRate, -push * Laws.G / speed, pull * Laws.G / speed);

		// Past a steep bank, pulling no longer climbs: let the bank loop level the wings first.
		float cos = Mathf.Cos(s.Bank);
		if (cos < 0.2f) return 0f;
		float pitchRate = pathRate / Mathf.Max(cos, 0.5f) + Laws.G * Mathf.Tan(s.Bank) * Mathf.Sin(s.Bank) / speed;
		return Mathf.Clamp(pitchRate / a.PitchRate, -1f, 1f);
	}

	// Returns stick, right positive, and the turn rate that keeps the nose in line with the turn.
	internal (float roll, float yaw) Track(in FlightState s, in Authority a, float target, float maxBank, float dt, float gain = TurnGain)
	{
		float speed = Mathf.Max(s.Speed, 20f);
		float turn = gain * Laws.AngleError(s.Track, target);
		float bank = Mathf.Clamp(Mathf.Atan(speed * turn / Laws.G), -maxBank, maxBank);
		bankCommand = Mathf.MoveTowards(bankCommand, bank, BankSlew * dt);
		float rate = Mathf.Clamp(BankGain * Laws.AngleError(s.Bank, bankCommand), -MaxRollRate, MaxRollRate);
		rollTrim = Mathf.Clamp(rollTrim + 0.1f * (rate - s.RollRate) / a.RollRate * dt, -0.2f, 0.2f);
		// The second part hurries along planes that are slow to start and stop rolling.
		return (Mathf.Clamp((rate + (rate - s.RollRate)) / a.RollRate + rollTrim, -1f, 1f), Laws.G * Mathf.Sin(s.Bank) / speed);
	}
}

internal enum VerticalMode { Altitude, VerticalSpeed, Pitch, LevelChange, Terrain }

// How the plane gets to the selected altitude. Every mode ends in Altitude, which then holds it.
internal class VerticalLaw
{
	internal VerticalMode Mode { get; private set; }
	internal float ClimbRate, Pitch;
	private bool levelling;
	private float captured = float.MaxValue;
	private float speedBefore, accel, climb;

	internal void Select(VerticalMode mode, in FlightState s)
	{
		Mode = mode;
		levelling = false;
		captured = float.MaxValue;
		ClimbRate = climb = s.ClimbRate;
		Pitch = s.Pitch;
		speedBefore = s.Speed;
		accel = 0f;
	}

	// Ends a level change before the level-off, so that the engine can go for the cruise speed. Climbs or descends no faster than now.
	internal void Capture(in FlightState s)
	{
		if (Mode != VerticalMode.LevelChange) return;
		Mode = VerticalMode.Altitude;
		captured = Mathf.Max(Mathf.Abs(s.ClimbRate), 3f);
	}

	// `maxClimb` and `maxDescent` are for Altitude mode, `steepest` limits climbs in the others. Returns stick, nose up positive.
	internal float Step(PlaneLaw plane, in FlightState s, in Authority a, float altitude, float speed, float maxClimb, float maxDescent, float steepest, float dt)
	{
		float error = altitude - s.Altitude, dive = 0.7f * s.Speed;
		float direction = Mode switch { VerticalMode.VerticalSpeed => ClimbRate, VerticalMode.Pitch => s.ClimbRate, _ => error };
		if (Mathf.Abs(error) is < 30f or > 335f) captured = float.MaxValue;
		maxClimb = Mathf.Min(maxClimb, captured);
		maxDescent = Mathf.Min(maxDescent, captured);
		// Starts levelling off 5 seconds early, because the climb rate trails its command.
		float near = Mathf.Max(Mathf.Abs(error) - 5f * Mathf.Abs(s.ClimbRate), 0f);
		if (Mode != VerticalMode.Altitude && error * direction > 0f && PlaneLaw.LevelOff(near) <= Mathf.Max(Mathf.Abs(s.ClimbRate), 1f))
		{
			Mode = VerticalMode.Altitude;
			levelling = true;
		}

		switch (Mode)
		{
			case VerticalMode.VerticalSpeed:
				return plane.Climb(s, a, Mathf.Clamp(ClimbRate, -dive, steepest), dt);
			case VerticalMode.Pitch:
				// Close to the stall the climb limit wins.
				return steepest < s.ClimbRate ? plane.Climb(s, a, steepest, dt) : plane.PitchHold(s, a, Pitch, dt);
			case VerticalMode.LevelChange:
				// The engine is at full or idle power, so climbing more or less steeply is what holds the speed.
				accel += ((s.Speed - speedBefore) / dt - accel) * dt;
				speedBefore = s.Speed;
				float wanted = Mathf.Clamp(0.08f * (speed - s.Speed), -1.5f, 1.5f);
				climb += 0.3f * (accel - wanted) / Laws.G * s.Speed * dt;
				climb = error > 0f ? Mathf.Clamp(climb, Mathf.Min(0f, steepest), Mathf.Max(0f, steepest)) : Mathf.Clamp(climb, -dive, 0f);
				return plane.Climb(s, a, climb, dt, 5f);
			default:
				// Levelling off from a steeper climb than Altitude mode uses by itself.
				if (levelling && s.ClimbRate < maxClimb && s.ClimbRate > -maxDescent) levelling = false;
				return levelling ? plane.Climb(s, a, PlaneLaw.LevelOff(error), dt) : plane.Altitude(s, a, altitude, maxClimb, maxDescent, dt);
		}
	}
}

internal static class ShipLaw
{
	// Seconds a ship takes to follow a turn rate command: longer than the rudder lag of every BOTE ship.
	private const float Lag = 3f;
	internal const float TurnGain = 0.25f / Lag;

	// shortcut: a fit to BOTE's 7 ships with some margin, because hull drag isn't in one readable place. Read the drag if another ship turns wider.
	internal static float TurnRadius(float speed, float yaw) => Mathf.Max(speed, 1f) * Mathf.Max(5f * Mathf.Pow(yaw, -0.75f), 20f);

	// Returns rudder, right positive.
	internal static float Heading(in FlightState s, in Authority a, float target)
	{
		float rate = Laws.TurnRate(Laws.AngleError(s.Track, target), TurnGain, 0.5f * a.Yaw);
		return Mathf.Clamp((rate - s.YawRate) / (Lag * a.Yaw), -1f, 1f);
	}
}

internal class SpeedLaw
{
	private float before, targetBefore, change;
	private bool braking, settling;
	internal float Throttle;

	internal void Reset(float speed, float throttle)
	{
		before = speed;
		Throttle = throttle;
		change = 0f;
		braking = settling = false;
	}

	// For a level change: goes to full or idle power as fast as the climb can take up the change.
	internal void MoveTo(float throttle, float speed, float accel, float dt)
	{
		Throttle = Mathf.MoveTowards(Throttle, throttle, Mathf.Clamp(4f * Laws.G / (accel * Mathf.Max(speed, 20f)), 0.02f, 0.2f) * dt);
		before = speed;
	}

	// For landings: follows a falling target closely, up to a brisk 2.5 m/s2, instead of easing towards it.
	// Idle and the airbrakes, which open at exactly zero throttle, do what the throttle alone can't.
	internal void Approach(float speed, float target, float accel, float max, float dt, float open, float shut = 0f)
	{
		float targetRate = Mathf.Clamp((target - targetBefore) / dt, -1.5f, 1.5f);
		targetBefore = target;
		float wanted = Mathf.Clamp(0.15f * (target - speed) + targetRate, -2.5f, 2.5f);
		Throttle = Mathf.Clamp(Throttle + 0.5f / accel * (wanted * dt - (speed - before)), 0.01f, max);
		change += ((speed - before) / dt - change) * dt;
		before = speed;
		float excess = speed - target;
		// Closes them early enough for the engine to catch the speed.
		if (braking) braking = excess > Mathf.Max(-1.5f * (change - targetRate), 0f) + shut;
		// The middle part keeps planes with a lot of drag from opening and closing them over and over.
		else braking = (excess > open + 3f && excess > -3f * change) || (excess > open && Throttle <= 0.01f && change > wanted);
		if (braking) Throttle = 0f;
	}

	// For planes in normal flight: gentle, but idles and opens the airbrakes when far too fast.
	internal void Cruise(float speed, float target, float accel, float dryAccel, float max, float dt)
	{
		float excess = speed - target;
		if (!settling && (excess > 25f || (excess > 10f && Throttle <= 0.01f))) settling = true;
		if (settling)
		{
			// Also brings the engine back up quickly after that.
			Approach(speed, target, dryAccel, max, dt, 10f);
			settling = braking || Mathf.Abs(excess) > 1f || Mathf.Abs(change) > 0.2f;
			return;
		}
		targetBefore = target;
		change += ((speed - before) / dt - change) * dt;
		Step(speed, target, accel, false, 0.01f, max, dt);
	}

	// Works on throttle changes, so a throttle at its limit never winds up.
	internal void Step(float speed, float target, float accel, bool ship, float min, float max, float dt)
	{
		float gain = ship ? 0.1f : 0.25f, slow = ship ? 0.02f : 0.05f;
		float error = Mathf.Clamp(target - speed, -40f, 40f);
		Throttle = Mathf.Clamp(Throttle + gain / accel * (slow * error * dt - (speed - before)), min, max);
		before = speed;
	}
}

internal static class SpeedPlan
{
	// Whether to fly the climb speed: until 1000 ft to go. Changes of up to 1100 ft keep the cruise speed.
	internal static bool Climbing(bool climbing, float altitudeError) => Mathf.Abs(altitudeError) > (climbing ? 305f : 335f);
}

// Flies to a waypoint's altitude and speed: climbs and speeds up at once, but descends and slows down just in time.
internal static class Profile
{
	// Reaches the speed this many seconds early, to have time to settle.
	private const float Early = 6f;
	private const float Slowing = 0.7f;

	private static float Path(float altitude, float distance, float speed, float angle) =>
		altitude + Mathf.Tan(angle) * Mathf.Max(distance - (Early + PlaneLaw.LevelOffDelay(speed * Mathf.Sin(angle))) * speed, 0f);

	internal static bool Start(in FlightState s, float altitude, float distance, float angle) =>
		s.Altitude <= altitude || Path(altitude, distance, s.Speed, angle) <= s.Altitude + 3f * s.Speed * Mathf.Tan(angle);

	// The climb rate for a descent that reaches the altitude at the waypoint.
	internal static float Descend(in FlightState s, float altitude, float distance, float angle, float maxDescent)
	{
		float path = Path(altitude, distance, s.Speed, angle), slope = path > altitude ? s.Speed * Mathf.Sin(angle) : 0f;
		float climb = Mathf.Clamp(0.15f * (path - s.Altitude) - slope, -maxDescent, 0f);
		return Mathf.Max(climb, PlaneLaw.LevelOff(altitude - s.Altitude));
	}

	internal static bool SlowDown(float speed, float wanted, float distance) =>
		speed <= wanted || distance < (speed * speed - wanted * wanted) / (2f * Slowing) + Early * speed;
}

internal static class Route
{
	// True when it is time to turn towards the next point. `next` is where the point after this one lies, seen from the vehicle.
	internal static bool Passed(Vector2 toPoint, Vector2? next, Vector2 velocity, float turnRadius, float closeEnough)
	{
		float distance = toPoint.magnitude;
		float lead = closeEnough;
		if (next is Vector2 n)
		{
			float corner = Mathf.Min(Vector2.Angle(toPoint, n - toPoint), 120f) * Mathf.Deg2Rad;
			lead = Mathf.Max(lead, turnRadius * Mathf.Tan(corner / 2f));
		}
		// A point inside the turning circle can't be reached: once it is behind, take it as done instead of circling it.
		return distance < lead || (distance < 2.5f * turnRadius && Vector2.Dot(toPoint, velocity) < 0f);
	}
}

// A racetrack: over the fix on the inbound heading, half a turn, the outbound leg, half a turn back.
// Positions are (east, north) in metres.
internal class Hold
{
	internal Vector2 Fix;
	// The heading flown towards the fix.
	internal float Inbound;
	internal bool RightTurns = true, OnOutbound = true;
	// In the second half of a turn, when it may need more bank than planned to end on the line.
	internal bool RollingOut { get; private set; }

	// Standard rate, 3 degrees a second, or what the bank limit allows if that is less. Leaves some bank for corrections.
	internal static float TurnBank(float speed, float maxBank) => Mathf.Min(Mathf.Atan(speed * 3f * Mathf.Deg2Rad / Laws.G), Mathf.Atan(0.8f * Mathf.Tan(maxBank)));

	internal Hold Copy() => (Hold)MemberwiseClone();

	private static Vector2 Along(float heading) => new(Mathf.Sin(heading), Mathf.Cos(heading));

	internal Vector2 Across => Along(Inbound + (RightTurns ? 0.5f : -0.5f) * Mathf.PI);

	private float width, turnRadius;
	private bool turning, started;

	// Returns the track to fly. `radius` is the turn radius at the planned bank, `gain` the turn rate the heading law gives per radian
	// of error. With `bankTurns`, the outbound turn keeps its bank whatever the speed does, and the outbound leg lies where it ends.
	internal float Track(Vector2 position, float track, float speed, float radius, float leg, float gain, bool bankTurns)
	{
		var fromFix = position - Fix;
		float past = Vector2.Dot(fromFix, Along(Inbound)), across = Vector2.Dot(fromFix, Across), side = RightTurns ? 1f : -1f;
		if (!started || (!OnOutbound && past > 0f))
		{
			started = OnOutbound = true;
			width = 2f * radius;
			turning = bankTurns && Mathf.Abs(Laws.AngleError(track, Inbound)) < 0.5f * Mathf.PI;
		}
		else if (OnOutbound && !turning)
		{
			// Some speed gain can be made up with more bank. After more than that, the way back needs a wider hold.
			if (radius > 0.5f * Slack * width || width > 8f * radius) width = 2f * radius;
			// The width also matters when joining: turning back too close to the inbound line would overshoot it.
			if (past < -leg && Mathf.Abs(across - width) < 0.2f * radius)
			{
				OnOutbound = false;
				turnRadius = 0.5f * across;
			}
		}

		if (!OnOutbound) return Follow(fromFix, Inbound, track, speed, Mathf.Clamp(turnRadius, radius / Slack, radius), gain);
		if (turning)
		{
			float left = Mathf.Repeat(side * (Inbound + Mathf.PI - track) + 0.5f * Mathf.PI, 2f * Mathf.PI) - 0.5f * Mathf.PI;
			if (left > 0.4f)
			{
				RollingOut = false;
				return track + side * Mathf.Min(left, 1.2f);
			}
			turning = false;
			width = across + radius * (1f - Mathf.Cos(left));
		}
		return Follow(fromFix - width * Across, Inbound + Mathf.PI, track, speed, radius, gain);
	}

	private float Follow(Vector2 fromLine, float heading, float track, float speed, float radius, float gain)
	{
		float result = Line(fromLine, heading, track, speed, radius, gain, out bool rollingOut);
		RollingOut = rollingOut;
		return result;
	}

	// How much tighter than planned a turn may get: the bank kept in reserve.
	private const float Slack = 1.25f;

	// The racetrack as a line to draw, starting at the fix.
	internal IEnumerable<Vector2> Outline(float radius, float leg)
	{
		Vector2 ahead = Along(Inbound), across = Across, middle = Fix + radius * across;
		for (int end = 0; end < 2; end++)
		{
			for (int i = 0; i <= 8; i++)
			{
				float angle = i * Mathf.PI / 8f;
				yield return middle + radius * (Mathf.Sin(angle) * ahead - Mathf.Cos(angle) * across);
			}
			middle -= leg * ahead;
			ahead = -ahead;
			across = -across;
		}
		yield return Fix;
	}

	// Joins a straight line at up to 90 degrees, then rolls out onto it along a circle of this radius.
	internal static float Line(Vector2 fromLine, float heading, float track, float speed, float radius, float gain, out bool rollingOut)
	{
		float rollTime = 0.4f / gain, settleTime = 2.25f / gain;
		float drift = speed * Mathf.Sin(track - heading);
		float offset = Vector2.Dot(fromLine, Along(heading + 0.5f * Mathf.PI)) + rollTime * drift;
		float circle = Mathf.Acos(1f - Mathf.Min(Mathf.Abs(offset) / radius, 1f)), near = Mathf.Abs(offset) / (Mathf.Max(speed, 1f) * settleTime);
		rollingOut = Mathf.Abs(offset) < 1.2f * radius;
		float slope = near < circle ? 1f / (Mathf.Max(speed, 1f) * settleTime) : rollingOut ? 1f / (radius * Mathf.Sin(circle)) : 0f;
		// The heading law trails a moving target, so aim ahead by as much as it trails.
		float ahead = Mathf.Clamp(-slope * drift, -1.2f * speed / radius, 1.2f * speed / radius) / gain;
		return heading - Mathf.Sign(offset) * Mathf.Min(near, circle) + ahead;
	}
}
