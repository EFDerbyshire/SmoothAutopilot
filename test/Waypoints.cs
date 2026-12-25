// Straight routes whose points have an altitude and a speed.
using System;
using System.Collections.Generic;
using SmoothAutopilot;
using static UnityEngine.Mathf;

internal static class WaypointTest
{
	private const float dt = 0.02f, D = 57.29578f;

	internal static void Run(Action<bool, string> check, Dictionary<string, float[]> frames, bool verbose)
	{
		foreach (var (name, a) in frames)
			foreach (int i in new[] { 1, 2, 7, 11, 12 })
				foreach (float m in new[] { 1.2f, 1.7f })
					foreach (float angle in new[] { 3f, 5f, 10f })
						foreach (var (start, points) in new[] { (3000f, new[] { (50000f, 500f, -20f), (90000f, 2000f, 5f) }), (2000f, new[] { (45000f, 1000f, 0f), (60000f, 700f, -40f), (90000f, 650f, 5f) }), (3000f, new[] { (6000f, 500f, 0f), (60000f, 3000f, 0f) }) })
						{
							var f = Data.Planes[i]; float V = f[1] * m, altitude = start, speed = V, t = 0, gone = 0; int next = 0;
							var x = new TerrainTest.Plane(f, a, V, start, 0, 0) { A = f[0] < 5 ? 3 : 6 }; var law = new PlaneLaw(); law.Reset(x.State); var sl = new SpeedLaw(); sl.Reset(V, 0.5f); var vert = new VerticalLaw(); vert.Select(VerticalMode.Altitude, x.State); string log = ""; bool ok = true; float top = 1, low = 1, steepest = 0;
							for (; next < points.Length && t < 3000; t += dt)
							{
								var s = x.State; var (at, wantedH, dv) = points[next]; float left = at - x.pos.y, wantedV = V + dv;
								if (left < 0) { log += $" [{next}: {s.Altitude - wantedH:F0} m, {s.Speed - wantedV:F1} m/s off]"; if (!(start == 3000 && next == 0 && at < 10000)) ok &= Abs(s.Altitude - wantedH) < 25 && Abs(s.Speed - wantedV) < 4; next++; continue; }
								if (Profile.SlowDown(s.Speed, wantedV, left)) speed = wantedV;
								if (altitude != wantedH && Profile.Start(s, wantedH, left, angle / D)) altitude = wantedH;
								float slope = s.Speed * Sin(10 / D);
								float ps = altitude == wantedH && s.Altitude > altitude + 3 ? law.Climb(s, x.Stick, Profile.Descend(s, altitude, left, angle / D, 1.6f * s.Speed * Sin(angle / D)), dt) : vert.Step(law, s, x.Stick, altitude, speed, slope, slope, slope * 4, dt);
								var (rs, _) = law.Track(s, x.Stick, 0, 0.5f, dt); sl.Cruise(x.V, speed, x.A, x.A / 1.5f, 0.89f, dt); x.Fly(ps, rs, sl.Throttle); top = Max(top, x.load); low = Min(low, x.load); steepest = Max(steepest, -x.g * D);
							}
							string line = $"waypoints {name} plane {i} x{m} ({V:F0} m/s) at {angle} deg from {start}:{log} {low:F1} to {top:F1} G, steepest {steepest:F0}";
							check(ok && next == points.Length && low > 0.2f && top < 2 && steepest < 1.9f * angle + 1.5f, line); if (verbose) Console.WriteLine(line);
						}
	}
}
