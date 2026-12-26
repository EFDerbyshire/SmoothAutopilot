using HarmonyLib;
using UnityEngine;

namespace SmoothAutopilot;

// shortcut: only writes the log. Remove it once helicopters and the Tarantula fly well at every speed.
// Notes how your own aircraft behaves while it slows down to a hover, and helicopters at any speed, twice a second.
[HarmonyPatch(typeof(Aircraft), nameof(Aircraft.FilterInputs))]
internal static class HoverLog
{
	private static Aircraft aircraft;
	private static INozzleGauge nozzle;
	private static IWingAngleGauge wing;
	private static Vector3 velocity;
	private static float before;

	private static void Postfix(Aircraft __instance)
	{
		if (Time.timeSinceLevelLoad < before + 0.5f && Time.timeSinceLevelLoad >= before || !GameManager.IsLocalAircraft(__instance)) return;
		var a = __instance;
		var data = a.GetAircraftParameters();
		float passed = Time.timeSinceLevelLoad - before;
		var force = (a.rb.linearVelocity - velocity) / passed + 9.81f * Vector3.up;
		velocity = a.rb.linearVelocity;
		before = Time.timeSinceLevelLoad;
		if (aircraft != a)
		{
			aircraft = a;
			nozzle = a.GetComponentInChildren<INozzleGauge>();
			wing = a.GetComponentInChildren<IWingAngleGauge>();
			return;
		}
		if (!data.verticalLanding || Flight.IsShip(a) || a.disabled || a.radarAlt < 0.3f || !Helicopter.Is(a) && a.speed > Mathf.Max(1.6f * data.landingSpeed, 60f) || passed is < 0f or > 1f) return;
		var input = a.GetInputs();
		var body = a.cockpit.xform;
		Vector3 moving = body.InverseTransformDirection(a.rb.linearVelocity - a.GetWindVelocity()), pull = body.InverseTransformDirection(force);
		float angle = nozzle?.GetNozzleAngle() ?? wing?.GetWingAngle() ?? 0f;
		Plugin.Log.LogInfo($"Hover: {data.name} t {before:F1} height {a.radarAlt:F1} forward {moving.z:F1} side {moving.x:F1} climb {velocity.y:F1} pitch {Mathf.Asin(body.forward.y) * Mathf.Rad2Deg:F1} roll {-Mathf.Asin(body.right.y) * Mathf.Rad2Deg:F1} force up {pull.y:F1} ahead {pull.z:F1} side {pull.x:F1} throttle {input.throttle:F2} axis {input.customAxis1:F2} angle {angle:F0} stick {input.pitch:F2} {input.roll:F2} {input.yaw:F2} mass {a.GetMass():F0} auto {a.IsAutoHoverEnabled()} gear {a.gearDeployed}");
	}
}
