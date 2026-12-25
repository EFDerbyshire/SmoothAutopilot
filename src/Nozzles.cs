namespace SmoothAutopilot;

// The game has two nozzle systems. Both pick an angle by themselves until the player moves the nozzles.
internal static class Nozzles
{
	internal static void TakeOver(Aircraft aircraft)
	{
		if (aircraft.GetComponentInChildren<SwivelDuctSystem>() is { } swivel) swivel.swivelDuctMode = SwivelDuctSystem.SwivelDuctMode.Manual;
		if (aircraft.GetComponentInChildren<DuctedThrustSystem>() is { } ducts) ducts.mode = DuctedThrustSystem.DuctedThrustMode.Manual;
	}
}
