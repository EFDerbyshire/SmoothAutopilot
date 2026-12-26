using System;
using System.Collections.Generic;
using UnityEngine;

namespace SmoothAutopilot;

internal enum LandingPhase { Pattern, Initial, Break, Final, Flare, Rollout, GoAround, Stopped, GaveUp }

// Positions are (east, north) from the touchdown point, in metres. On a ship, everything is relative to the moving deck.
internal struct LandingState
{
	internal Vector2 Position, Velocity;
	// Of the wheels above the touchdown point, and above what is below them.
	internal float Height, Clearance;
	internal float Airspeed, ClimbRate;
	// Lowest safe height for the next stretch before final.
	internal float Floor;
	internal bool GearDown, RunwayBlocked, Hooked;
}

// Flies to the runway's extended centreline, down the glide slope, touches down and stops. Pure maths, like the other laws.
internal class Landing
{
	internal const float Slope = 0.06f, MaxGoArounds = 3;
	private const float Pi = Mathf.PI;

	// `heading` is the runway's, `length` and `width` its size. `hook` is for catching a wire on a carrier.
	// `overhead` flies CASE I: past the carrier's right side, a hard left turn ahead of it, back along its left side and one turn onto the deck.
	internal Landing(float heading, float approachSpeed, float maxBank, float length, float beforeTouchdown, float width, bool hook, bool overhead = false)
	{
		this.overhead = overhead;
		Heading = headingBefore = heading;
		this.approachSpeed = approachSpeed;
		// CASE I banks steeper than that anyway, and its turns only fit together from 30 degrees on.
		this.maxBank = overhead ? Mathf.Max(maxBank, Pi / 6f) : maxBank;
		this.length = length;
		this.beforeTouchdown = beforeTouchdown;
		this.width = width;
		this.hook = hook;
	}

	// The runway's heading. A ship can turn, so this follows it.
	internal float Heading;
	internal float PatternSpeed { get; private set; }
	internal float Radius { get; private set; }
	internal float Gate { get; private set; }
	private readonly float approachSpeed, maxBank, length, beforeTouchdown, width;
	private readonly bool hook;
	internal bool Hook => hook;

	// CASE I: 800 ft past the ship, 600 ft on the way back, and how far beside and ahead of the touchdown point it passes.
	private const float High = 245f, Low = 185f, Aside = 150f, Ahead = 300f;
	private const float Steepest = Pi / 3f;
	private readonly bool overhead;
	internal bool Overhead => overhead;
	// CASE I: past the ship once, or after a go-around, so the next turn is the one onto the deck.
	private bool downwind;
	private bool Joining => overhead && !downwind;
	// Still on the way there, before anything that depends on the ship.
	internal bool Early => Phase == LandingPhase.Pattern && !downwind;

	// How steeply it may bank. CASE I needs more, as far as the wings can carry that at this speed.
	internal float Bank(float airspeed) => !overhead || Phase == LandingPhase.Final && atGroove ? maxBank
		: Mathf.Max(maxBank, Mathf.Min(Steepest, Mathf.Acos(1f / Mathf.Max(1.1f * airspeed * airspeed / (approachSpeed * approachSpeed), 1.05f))));

	// The game's own estimate of braking, plus 1 second to get going.
	internal static float StoppingDistance(float speed) => speed * speed / 12f + speed;

	// +1 when the turn onto final goes right.
	private float side = 1f, startHeight, inPhase, circled;
	private bool caught, atDeck, atGroove, onCircle;
	// How fast the runway turns, in radians a second.
	private float turning, headingBefore, drift, acrossBefore;

	// How fast it flies while it is still far from the approach.
	internal float FarSpeed;

	internal LandingPhase Phase { get; private set; }
	internal int GoArounds { get; private set; }
	internal string Reason { get; private set; }
	// Why it flies another circle before final, or null.
	internal string Waiting { get; private set; }

	// What to fly.
	internal float Track { get; private set; }
	internal float Speed { get; private set; }
	// In the pattern and a go-around `Height` counts, after that `Climb`.
	internal float Height { get; private set; }
	internal float Climb { get; private set; }
	internal bool UseClimb => Phase is LandingPhase.Final or LandingPhase.Flare or LandingPhase.Rollout;
	// How hard the climb rate may change, m/s2.
	internal float ClimbAccel => Phase == LandingPhase.Final ? 2.5f : 4f;
	// Lines up more briskly on final, where there is less time for it.
	internal float TurnGain => UseClimb ? 1.4f * PlaneLaw.TurnGain : PlaneLaw.TurnGain;
	// Near enough for a ship to stop turning so hard. On final the line would swing away too fast.
	internal bool Near(Vector2 position) => (Phase is LandingPhase.Pattern or LandingPhase.Final) && position.magnitude < 2f * Gate;
	// For the log.
	internal string Lineup { get; private set; }
	internal bool Gear { get; private set; }
	// Closes the airbrakes this far from the speed. On long descents that keeps them from opening again and again.
	internal float ShutBrakes => Phase == LandingPhase.Pattern ? -4f : 0f;
	// Not close to a deck, where gusts would open them for nothing and cost height.
	internal float OpenBrakes => hook && atDeck ? 100f : 5f;
	internal bool Idle { get; private set; }
	internal bool FullPower { get; private set; }
	internal float Brake { get; private set; }

	// Climbs no faster than the engine can keep up with.
	internal float ClimbLimit(float airspeed, float steepest) => airspeed * Mathf.Sin(steepest) * Mathf.Lerp(0.05f, 1f, Mathf.InverseLerp(0.95f * approachSpeed, 1.15f * approachSpeed, airspeed));

	private float GateHeight => Joining ? High : Slope * Gate;
	private static Vector2 Along(float heading) => new(Mathf.Sin(heading), Mathf.Cos(heading));
	private Vector2 GatePoint => -Gate * Along(Heading) + (Joining ? Aside : 0f) * Along(Heading + 0.5f * Pi);
	private Vector2 Center(float side) => GatePoint + side * Radius * Along(Heading + 0.5f * Pi);
	// How far the turn onto final still has to go, in radians.
	private float Left(float bearing, float side)
	{
		float left = Mathf.Repeat(side * (Heading - bearing) - 0.5f * Pi, 2f * Pi);
		// Straight in, the turn is nothing, not a full circle.
		return left > 2f * Pi - 0.35f ? 0f : left;
	}

	// The way from here to the point where final starts, in steps of 500 m.
	internal IEnumerable<Vector2> Path(Vector2 from) => Path(from, side);

	// All of the way to the deck, to draw it.
	internal IEnumerable<Vector2> Plan(Vector2 from)
	{
		if (Phase is LandingPhase.Pattern or LandingPhase.Break) foreach (var point in Path(from)) yield return point;
		if (!Joining) yield break;
		Vector2 ahead = Along(Heading), right = Along(Heading + 0.5f * Pi);
		var later = (Landing)MemberwiseClone();
		later.TurnBack();
		var turn = Ahead * ahead + (Aside - later.Radius) * right;
		for (float angle = 0.5f * Pi; angle >= -0.5f * Pi; angle -= 0.4f) yield return turn + later.Radius * Along(Heading + angle);
		foreach (var point in later.Path(turn - later.Radius * right)) yield return point;
	}

	private IEnumerable<Vector2> Path(Vector2 from, float side)
	{
		Vector2 center = Center(side), out_ = from - center;
		float distance = out_.magnitude, bearing = Mathf.Atan2(out_.x, out_.y);
		if (distance > Radius)
		{
			bearing += side * Mathf.Acos(Radius / distance);
			var tangent = center + Radius * Along(bearing);
			float straight = (tangent - from).magnitude;
			for (float d = 500f; d < straight; d += 500f) yield return Vector2.Lerp(from, tangent, d / straight);
		}
		// From inside the circle it first has to spiral out.
		for (float left = Left(bearing, side) + (distance < 0.7f * Radius ? 2f * Pi : 0f); left > 0f; left -= 500f / Radius) yield return center + Radius * Along(Heading - side * (0.5f * Pi + left));
		yield return GatePoint;
	}

	// Picks the shorter way round, unless the ground there is too high. `ground` gives its height above the touchdown point.
	internal void Start(in LandingState s, Func<Vector2, float> ground)
	{
		downwind = false;
		// Keeps a lower speed it already has, instead of speeding up for the turn and slowing down again.
		PatternSpeed = Mathf.Clamp(s.Airspeed, 1.15f * approachSpeed, (overhead ? 1.8f : 1.3f) * approachSpeed);
		// Leaves some bank for corrections, like the holds.
		Radius = PatternSpeed * PatternSpeed / (Laws.G * 0.8f * Mathf.Tan(maxBank));
		// A minute to slow down and settle, more for fast planes, which turn wide.
		Gate = overhead ? 5500f : Mathf.Max(60f * PatternSpeed, 2.2f * Radius);
		var from = s.Position;
		float Cost(float side)
		{
			float cost = 0f;
			foreach (var point in Path(from, side)) cost += 500f + 20f * Mathf.Max(ground(point) + 100f - GateHeight, 0f);
			return cost;
		}
		side = Cost(1f) <= Cost(-1f) ? 1f : -1f;
		startHeight = Mathf.Max(s.Height, GateHeight);
		FarSpeed = s.Airspeed;
		Enter(LandingPhase.Pattern);
	}

	// CASE I, from ahead of the ship: a left turn back and one onto the deck.
	private void TurnBack()
	{
		downwind = true;
		side = -1f;
		PatternSpeed = 1.05f * approachSpeed;
		Radius = PatternSpeed * PatternSpeed / (Laws.G * 0.8f * Mathf.Tan(maxBank));
		// Real pilots have 15 to 18 seconds between the end of the turn and the deck.
		Gate = Mathf.Max(18f * PatternSpeed, 1200f);
		Enter(LandingPhase.Break);
	}

	private void Enter(LandingPhase phase)
	{
		Phase = phase;
		Waiting = null;
		inPhase = circled = 0f;
		Idle = FullPower = atDeck = atGroove = onCircle = false;
		Brake = 0f;
	}

	private void GoAround(string reason)
	{
		GoArounds++;
		caught = false;
		Reason = reason;
		Enter(GoArounds > MaxGoArounds ? LandingPhase.GaveUp : LandingPhase.GoAround);
	}

	internal void Step(in LandingState s, float dt)
	{
		inPhase += dt;
		turning += (Mathf.Clamp(Laws.AngleError(headingBefore, Heading) / dt, -0.03f, 0.03f) - turning) * dt / 2f;
		headingBefore = Heading;
		Vector2 ahead = Along(Heading), right = Along(Heading + 0.5f * Pi);
		float along = Vector2.Dot(s.Position, ahead), across = Vector2.Dot(s.Position, right), closing = Mathf.Max(Vector2.Dot(s.Velocity, ahead), 1f);
		float ground = s.Velocity.magnitude, track = Mathf.Atan2(s.Velocity.x, s.Velocity.y);
		float remaining = length - beforeTouchdown - along;
		switch (Phase)
		{
			case LandingPhase.Pattern:
				Pattern(s, ground, dt);
				break;
			case LandingPhase.Initial:
				Track = Hold.Line(s.Position - Aside * right, Heading, track, ground, Radius, TurnGain, out _);
				Speed = PatternSpeed;
				Height = Mathf.Max(High, s.Floor);
				if (along > Ahead) TurnBack();
				break;
			case LandingPhase.Break:
				Speed = PatternSpeed;
				Height = Mathf.Max(Mathf.Min(High, Mathf.Max(s.Height, Low)), s.Floor);
				// Always to the left, until the way back is close enough for the shorter way round to be the same.
				Pattern(s, ground, dt);
				float left = Mathf.Repeat(track - Track, 2f * Pi);
				Track = track - Mathf.Min(left, 1.2f);
				if (left < 1f || left > 1.8f * Pi) Enter(LandingPhase.Pattern);
				break;
			case LandingPhase.Final:
			case LandingPhase.Flare:
				atGroove |= -along < Gate;
				// A turning ship swings the line sideways, more the farther out: fly along with that.
				Vector2 swing = Vector2.ClampMagnitude(turning * new Vector2(s.Position.y, -s.Position.x), 0.3f * ground), onLine = s.Velocity - swing;
				// Whatever else moves the deck sideways shows in how the distance from the line really changes.
				if (hook && inPhase > 0.1f) drift += (Mathf.Clamp((across - acrossBefore) / dt - Vector2.Dot(onLine, right), -10f, 10f) - drift) * dt / 2f;
				else drift = 0f;
				acrossBefore = across;
				onLine += drift * right;
				Lineup = $"{-along:F0} m out, {across:F1} m right of the line, deck turning {turning * Mathf.Rad2Deg:F2} deg/s, drifting {drift:F1} m/s";
				float lineTrack = Mathf.Atan2(onLine.x, onLine.y);
				Track = (overhead ? Follow(across, Heading, lineTrack, onLine.magnitude, 0f) : Hold.Line(s.Position, Heading, lineTrack, onLine.magnitude, Radius, TurnGain, out _)) + Laws.AngleError(lineTrack, track) + 2f * turning / TurnGain;
				Speed = Mathf.Min(approachSpeed + 0.01f * Mathf.Max(-along - 0.4f * Gate, 0f), PatternSpeed);
				// Early enough to be down in time, but not at a high speed.
				Gear |= s.Airspeed < 1.15f * approachSpeed || along > -30f * PatternSpeed;
				atDeck = along > -1000f;
				float slopeError = Slope * -along - s.Height;
				Climb = Mathf.Clamp(-Slope * closing + 0.4f * slopeError, -2f * Slope * closing, Slope * closing);
				string problem = -along > 1000f ? null
					: !hook && along > 0f && remaining < StoppingDistance(closing) ? "too little runway left"
					: Phase == LandingPhase.Flare ? null
					: Mathf.Abs(across) > Mathf.Max(0.4f * width, 0.05f * -along - 5f) ? $"not lined up, {Mathf.Abs(across):F0} m off"
					: -along > 200f && Mathf.Abs(slopeError) > 10f + 0.02f * -along ? "too high or too low"
					: -along > 200f && s.Airspeed > 1.25f * approachSpeed ? "too fast"
					: !s.GearDown ? "the gear isn't down"
					: s.RunwayBlocked ? "the runway isn't clear" : null;
				if (problem != null && s.Clearance > 0.2f)
				{
					GoAround(problem);
					break;
				}
				if (!hook && along > -500f)
				{
					// Sinks slower the closer the wheels are to the runway.
					float above = along > -beforeTouchdown ? s.Clearance : s.Height;
					float flare = -Mathf.Max(above, 0f) / 3f - 0.8f;
					if (Phase == LandingPhase.Flare || flare > Climb)
					{
						if (Phase != LandingPhase.Flare) Enter(LandingPhase.Flare);
						Climb = Mathf.Max(flare, -Slope * closing);
						// The climb law trails, and there is no time to wait for it here.
						Climb += 0.5f * Mathf.Max(Climb - s.ClimbRate, 0f);
						Idle = above < 4f;
					}
				}
				if (s.Clearance < 0.15f && along > -beforeTouchdown - 50f) Enter(LandingPhase.Rollout);
				break;
			case LandingPhase.Rollout:
				Speed = approachSpeed;
				Climb = -1f;
				Track = Heading - Mathf.Clamp(across / Mathf.Max(3f * ground, 30f), -0.15f, 0.15f);
				// Without a wire there is no room to stop: full power, and off the end again.
				FullPower = hook && !s.Hooked && !caught && ground > 25f;
				caught |= s.Hooked;
				Idle = !FullPower;
				Brake = FullPower ? 0f : Mathf.Clamp01(inPhase - 0.5f);
				if (hook && !caught && (s.Clearance > 2f || remaining < 0f) && ground > 25f) GoAround("no wire caught");
				else if (!hook && s.Clearance > 1.5f && s.Airspeed > 0.8f * approachSpeed) Enter(LandingPhase.Flare);
				else if (ground < 1.5f) Enter(LandingPhase.Stopped);
				break;
			case LandingPhase.GoAround:
				Track = Heading;
				Speed = PatternSpeed;
				Height = Mathf.Max(overhead ? Low : GateHeight, s.Floor);
				FullPower = s.Height < 0.5f * GateHeight;
				if (s.Height > 0.6f * GateHeight && inPhase > 10f)
				{
					startHeight = GateHeight;
					FarSpeed = PatternSpeed;
					if (overhead) TurnBack();
					else Enter(LandingPhase.Pattern);
				}
				break;
		}
	}

	// CASE I has little time to line up, so it steers onto the turn and the line by how far off it is and which way it goes.
	// `off` is to the right of the line, `turn` how fast the line itself turns.
	private float Follow(float off, float line, float track, float speed, float turn) =>
		track + (turn + 0.35f * Mathf.Clamp(Laws.AngleError(track, line - Mathf.Clamp(0.1f * off / Mathf.Max(speed, 20f), -0.6f, 0.6f)), -1f, 1f)) / TurnGain;

	// A bank takes this many seconds to build up or to go.
	private const float RollTime = 1.8f;

	private void Pattern(in LandingState s, float ground, float dt)
	{
		Gear = false;
		// Aims from where it will be once a turn has built up.
		Vector2 out_ = s.Position + 2.5f * s.Velocity - Center(side), now = s.Position - Center(side);
		float distance = out_.magnitude, bearing = Mathf.Atan2(out_.x, out_.y), toGo = Mathf.Max(now.magnitude - Radius, 0f);
		// The heading law trails a turn, so aim ahead by as much as it trails.
		float lead = ground / Radius / PlaneLaw.TurnGain * Mathf.Clamp01(1f - (distance / Radius - 1f) * 5f);
		float turn = distance > Radius ? 0.5f * Pi + Mathf.Acos(Radius / distance) : 0.5f * Pi - Mathf.Min(2f * (1f - distance / Radius), 1f);
		Track = bearing + side * (turn + lead);
		// Slows down at 1.2 m/s2, and is done with it 8 seconds before the turn.
		Speed = Mathf.Clamp(FarSpeed, PatternSpeed, Mathf.Sqrt(PatternSpeed * PatternSpeed + 2.4f * Mathf.Max(toGo - 8f * PatternSpeed, 0f)));

		float left = Left(Mathf.Atan2(now.x, now.y), side), lowest = GateHeight + Slope * Radius * Mathf.Min(left, 0.5f * Pi);
		Height = Mathf.Max(Mathf.Clamp(startHeight, GateHeight, GateHeight + 0.05f * toGo), s.Floor);
		if (downwind)
		{
			// From 600 ft down to the glide slope, which it meets a quarter turn before the end.
			// The altitude law trails a falling height by about 6 seconds, so look ahead that far.
			float later = left - 6f * ground / Radius;
			lowest = left > Pi ? Low : Mathf.Min(Slope * (Gate + Radius * Mathf.Sin(Mathf.Min(later, 0.5f * Pi))) + 0.015f * Radius * Mathf.Max(later - 0.5f * Pi, 0f), Low);
			Height = Mathf.Max(lowest, s.Floor);
			Gear = s.Airspeed < 1.3f * approachSpeed;
			if (Phase == LandingPhase.Break) return;
			onCircle |= now.sqrMagnitude < Radius * Radius + RollTime * RollTime * ground * ground;
			if (onCircle)
			{
				float at = Mathf.Atan2(now.x, now.y);
				Track = Follow(now.magnitude - Radius, at - 0.5f * Pi, Mathf.Atan2(s.Velocity.x, s.Velocity.y), ground, -ground / Radius * ground / Mathf.Max(s.Airspeed, 20f));
			}
		}
		if (now.magnitude > 1.3f * Radius) return;
		circled += dt * ground / Radius;
		if (now.magnitude < 0.7f * Radius) return;
		if (circled > 10f * Pi)
		{
			Reason = s.Floor > GateHeight + 60f ? "the ground is too high there" : "it can't get low and slow enough";
			Enter(LandingPhase.GaveUp);
		}
		else if (left < (downwind ? RollTime * ground / Radius : 0.5f * Pi))
		{
			bool high = s.Height > lowest + 60f, late = -Vector2.Dot(s.Position, Along(Heading)) < 0.9f * Gate;
			// There is a minute left to slow down in, but a turn at too high a speed goes wide.
			bool fast = s.Airspeed > PatternSpeed * (1.3f - 0.15f * left / (0.5f * Pi));
			if (!high && !fast && !late) Enter(Joining ? LandingPhase.Initial : LandingPhase.Final);
			// Out of time: once more round the circle.
			else if (left < 0.1f) Waiting = high ? "too high" : fast ? "too fast" : "not lined up";
		}
		// Forgets the reason halfway round, in time for the next try.
		else if (left < Pi) Waiting = null;
	}
}
