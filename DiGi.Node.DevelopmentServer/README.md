# Development server of DiGi Node

A server for the checks of DiGi Node by hand ([DiGi.Node#12](https://github.com/DiGi-Organization/DiGi.Node/issues/12), [DiGi.Node#30](https://github.com/DiGi-Organization/DiGi.Node/issues/30)). It runs the real node
service with its timers, one account of its own and a development database. It is never deployed. The machines use a trial build of the tray
([16 §10](../../DiGi.Node/documentation/16%20-%20Interruptions%20and%20Slow%20Networks.md#10-facts-and-gate-checks)).

## What it refuses
- A database on another computer, or one whose name does not end with `_development`: the timers of the service change and delete rows.
- An address that is not private. The connection is **not encrypted**: use it only on a network you trust, and end the server after the checks.
- The routes of the account and the operator from any other computer (403). Commands work only on the computer of the server.

## Set up once
1. Copy `user files/Node_WebAPI_PostgreSQL_Test.conf` to `user files/Node_PostgreSQL_Development.conf` and set `DATABASE=node_development`.
2. Create the database; the script asks for the password of `postgres`. Run it in the folder of this file:
   ```powershell
   ..\..\DiGi.Node\Scripts\SetupNodeDatabase.ps1 -Database node_development -ConfPath "..\user files\Node_PostgreSQL_Development.conf"
   ```
3. For other machines, let them through the firewall, in a PowerShell run as administrator. Remove the rule after the checks with `Remove-NetFirewallRule`.
   ```powershell
   New-NetFirewallRule -DisplayName "DiGi Node development server" -Direction Inbound -Protocol TCP -LocalPort 5297 -Profile Private -RemoteAddress LocalSubnet -Action Allow
   ```
4. Make a trial key and pack the tray with `PackNode.ps1 -Trial -TrialServer "http://<address of this computer>:5297/"`.
5. Pack and sign `digi.canary` with the trial key (`PublishNodePackage.ps1 -Trial`, `SignNodePackage.ps1`), start the server, and upload the package with
   `UploadNodePackage.ps1 -HostUri http://localhost:5297 -ConfigurationPath "..\user files\Node_DevelopmentServer\Node_WebAPI.conf" -TrialKey "<public half>"`.

## Commands
Run `..\bin\DiGi.Node.DevelopmentServer\DiGi.Node.DevelopmentServer.exe` with:

| Command | What it does |
|---|---|
| `serve [--address <address>] [--port <port>] [--trial-key "<public half>"]` | Runs the server until Ctrl+C and prints every request of the machines. The port and the key are kept, the address is given at every start |
| `approve <code>` | Approves the pairing a tray shows |
| `run [<seconds>] [--machine <id>\|any]` | Queues a job that saves a checkpoint every second |
| `status` | Lists the machines and the last ten jobs |
| `cancel <job id>`, `remove <machine id>` | Cancels a job, removes a machine |

- The keys, artifacts and the state lie in `user files/Node_DevelopmentServer`, so the server can be ended and started during a job.
- **Pair the machines a day before the check in which a job moves to another one:** a machine takes a job for `any` machine only 24 hours after its pairing.
- End the server before a full build: Windows does not replace a program that runs.

**Tried on 2026-12-23** on one computer: the server was killed during a 30-second job and started again after 12 s; the job finished 35 s after it was queued, in the same attempt. A machine removed during a job
stopped its worker within 4 s.
