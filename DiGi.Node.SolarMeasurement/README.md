# Measurement of the solar check of DiGi Node

Shows how far the solar results of different processors differ, so the owner can approve the limits of the server's check
([DiGi.Node#15](https://github.com/DiGi-Organization/DiGi.Node/issues/15),
[07 §6.2](../../DiGi.Node/documentation/07%20-%20Security.md)). Every machine solves the same files, and the results are compared with the server's own code. It is never deployed.

## Steps
1. **Capture** on the workstation. The script reads about 1,000 buildings, spread over the county part, from the deployed API (GET only):
   ```powershell
   pwsh -NoProfile -ExecutionPolicy Bypass -File "..\..\DiGi.Node\Scripts\CaptureSolarMeasurement.ps1" -CountyId 78249
   ```
2. **Prepare** the set: `prepare [--radii 0,50,100]`.
3. **Publish** with .NET inside, into `..\bin\DiGi.Node.SolarMeasurement.SelfContained\publish`. Build everything first. **Every machine solves with this one publish, the workstation
   too:** building the facts builds `DiGi.Core` again, and `compare` refuses runs of two builds:
   ```powershell
   dotnet publish ".\DiGi.Node.SolarMeasurement.csproj" -c Release -r win-x64 --self-contained
   ```
4. **Look** at each candidate: `machine` shows its maths fingerprint in a few seconds. Machines with another fingerprint are the ones worth measuring;
   equal fingerprints do not prove equal results.
5. **Solve** on each machine, with the published folder and a folder that holds the `set` of the measurement: `solve --label <name> [--threads <count>] --directory <folder>`.
   The run has a low priority. It can be stopped with Ctrl+C and goes on with the same command, which also tries failed solves again. The server is the production database machine:
   only with the owner's explicit yes, `--threads 4`, at a quiet time.
6. **Compare** on the workstation, with each folder `results\<name>` copied back: `compare --reference <name of the server's run>`. It writes `report.md` and `outliers.csv`.

`solve --fma3 off` imitates a processor without FMA3. It shows what the check would do with an older machine and does not count as a processor type.

`compare --limits <file>` judges other limits beside those of today, without another solve:
```json
{ "Percentile": 0.99, "ShadingFactorSteps": 1, "Visibility_Percentile": 1e-9, "Visibility_Maximum": 1e-6, "SurfaceValue_Percentile": 1e-6, "SurfaceValue_Maximum": 1e-3, "BuildingEnergy_Maximum": 1e-3, "NearZero": 1e-6 }
```

## What it refuses
- A file of the set that is not the one the set was made with.
- A label that holds results of another machine, set or build.
- Comparing runs with another set, solver version, .NET or build of any library: that would measure the code, not the processor.
- A result folder that was renamed, or that holds tiles of two runs. Give every machine its own label when it solves.

What only one machine has (a tile, building, radius, surface or hour) is a gap: it alone means "disagree", and stands first in the report.

## Files
They lie in `user files/Node_SolarMeasurement`, or in the folder `--directory` names. They hold building data: never commit them or attach them to an issue.
`machine.json` holds no name of the machine and none of its user.

Exit codes: 0 done, 1 failed or stopped, 2 not understood.
