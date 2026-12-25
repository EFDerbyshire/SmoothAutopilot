# Building
You need the .NET 10 SDK, and the game with BepInEx 5 installed.

```
dotnet build src -c Release -p:GameManagedDir="<Nuclear Option folder>/NuclearOption_Data/Managed"
```

The mod is built as `src/bin/Release/netstandard2.1/SmoothAutopilot.dll`.

## Tests
The tests fly the autopilot in a simulation, without starting the game.

```
dotnet run --project test -p:GameManagedDir="<Nuclear Option folder>/NuclearOption_Data/Managed"
```
