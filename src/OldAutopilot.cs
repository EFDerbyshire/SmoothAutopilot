using System.Collections;
using BepInEx.Bootstrap;
using HarmonyLib;

namespace SmoothAutopilot;

// Keeps this mod and NOAutopilot from steering at the same time. Whichever was switched on last flies.
internal static class OldAutopilot
{
	internal const string Id = "com.qwerty1423.NOAutopilot";
	private static readonly Traverse data = Chainloader.PluginInfos.TryGetValue(Id, out var info) && info.Instance != null
		? Traverse.Create(info.Instance.GetType().Assembly.GetType("NOAutopilot.Core.APData")) : null;
	private static readonly Traverse<bool> enabled = data?.Field<bool>("Enabled");
	private static readonly Traverse<float> targetSpeed = data?.Field<float>("TargetSpeed");

	// Also true while its ground collision avoidance pulls up, which should win.
	internal static bool IsOn => enabled != null && enabled.Value;
	internal static bool HasThrottle => targetSpeed != null && targetSpeed.Value >= 0f;

	// Its own ground collision avoidance works in the same way. Two at once would fight over the stick.
	private static readonly Traverse<bool> guard = data?.Field<bool>("GCASEnabled");
	internal static bool HasGuard => guard != null && guard.Value;

	internal static void SwitchOff()
	{
		if (data == null) return;
		enabled.Value = false;
		ReleaseThrottle();
	}

	internal static void ReleaseThrottle()
	{
		if (data != null) targetSpeed.Value = -1f;
	}

	// It listens to the same right-clicks on the map and would draw a second route.
	internal static void ClearRoute()
	{
		if (data == null || !(data.Field("NavQueue").GetValue() is IList { Count: > 0 } points)) return;
		points.Clear();
		data.Field("NavEnabled").SetValue(false);
		Traverse.Create(Chainloader.PluginInfos[Id].Instance.GetType()).Method("RefreshNavVisuals").GetValue();
	}
}
