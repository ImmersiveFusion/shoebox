![An open box holding a small glowing system on a grid, one connection broken and sparking](.img/banner.jpg)

# Shoebox

**A small system you can break.**

Shoebox turns a Mermaid diagram of a system into real OpenTelemetry: you draw the
services, mark a call as broken, and fire one request through it. Use it to learn to
read traces, or to check that an OTLP backend shows a failure, a dead consumer, a
redeploy or a rename the way it should. To try it without installing anything, use the
hosted instance at [shoebox.deepcube.ai](https://shoebox.deepcube.ai); run this
repository when you want your own instance exporting to your own backend. If you want a
ready-made system that emits continuously without drawing anything, use
[Snowglobe](https://github.com/ImmersiveFusion/snowglobe) instead.

It is fully synthetic: no database, no cache and no real infrastructure behind it. The
diagram is the whole state.

![The Shoebox editor: example scenarios across the top, a Mermaid diagram on the left, the rendered system on the right with one broken call to a queue, and the result of run 3 below it with 6 spans, 1 failed, and a trace id](.img/screenshot.png)

<a id="running-it"></a>

## Quick start

Run your own copy, with the editor, on your machine. Commands are for a bash shell (on
Windows, Git Bash or WSL).

### Prerequisites

- **.NET 10 SDK.** The API targets `net10.0`.
- **Node.js 22.22.3 or later on the 22 line, 24.15.0 or later on the 24 line, or 26 and
  later.** This is the range the Angular 22 CLI accepts. On an older version `npm start`
  fails with a message that does not look like a version problem, while `npm ci` only
  warns.
- **git.**

Nothing else: no database, no Redis, no containers, no account.

### 1. Get the code

```bash
git clone https://github.com/ImmersiveFusion/shoebox.git
cd shoebox
```

### 2. Start the API

```bash
dotnet run --project src/Shoebox.Api
```

You should see `Now listening on: http://localhost:5168`. Leave it running.

### 3. Start the editor

In a second terminal, from the same `shoebox` folder:

```bash
npm --prefix src/Shoebox.Spa ci
npm --prefix src/Shoebox.Spa start
```

When the build finishes you should see the dev server address,
`http://localhost:4200/`. It forwards API calls to port 5168, so the API from step 2
must still be running.

### 4. Fire a request

Open <http://localhost:4200>. The example **Fails one run in five** is already loaded:
five workers, and only the third is broken.

Press the play button (**Fire one request**) three times. Each press shows a **Run**
panel with its span count, failed count and trace id. Runs 1 and 2 show `failed 0`;
run 3 shows `failed 1`.

Next to the play button you will see **No OTLP endpoint configured.** That is expected:
runs execute, they are just not exported yet. To see the traces in a backend, follow
[Send Shoebox telemetry to your own backend](docs/how-to/send-telemetry-to-your-backend.md).

## Example: drive the API from a script

With the API from step 2 running, paste this into a bash shell. It mints a shoebox, then
fires one request through a diagram whose database call is broken:

```bash
BASE=http://localhost:5168
ID=$(curl -s -X POST "$BASE/shoebox" | sed -E 's/.*"shoeboxId":"([^"]+)".*/\1/')
curl -s -X POST "$BASE/run?shoeboxId=$ID" \
  -H "Content-Type: application/json" \
  -d '{"diagram":"flowchart LR\n  api[Orders API] -->|broken: wrong table| db[(SQL Server)]","runIndex":1}'
echo
```

You should see one line of JSON containing `"failedSpanCount":1` and a `"traceId"`. The
same calls work against `https://shoebox.deepcube.ai`, which exports to a shared, public
backend, so use made-up service names there.

## Documentation

| Page | Read it when |
|---|---|
| [Reference](docs/reference.md) | You need the diagram syntax, the HTTP API, a setting, a limit or a rate limit |
| [How Shoebox turns a diagram into telemetry](docs/explanation.md) | You want to know why a run looks the way it does: broken database calls, phantoms, revisions, renames, cycles, metrics |
| [Send Shoebox telemetry to your own backend](docs/how-to/send-telemetry-to-your-backend.md) | You want the traces and metrics in Jaeger, Tempo, Grafana, SigNoz, a Collector or any OTLP backend |
| [Stage a rename or a redeploy](docs/how-to/stage-a-rename-or-redeploy.md) | You are testing how a backend handles scaling, rollouts and renamed services |
| [Instructions for agents (`/llms.txt`)](https://shoebox.deepcube.ai/llms.txt) | You are an agent, or are writing one, that drives Shoebox over HTTP |
| [CONTRIBUTING.md](CONTRIBUTING.md) | You want to build, test or change Shoebox |

## The family

| Project | What it is |
|---|---|
| **[Snowglobe](https://github.com/ImmersiveFusion/snowglobe)** | The sealed world, pre-made. One binary generating a 28-service system emitting logs, traces and metrics, with failures injected on purpose. You shake it. |
| **Shoebox** | The world you build. Start from a template, change it, fire one request, look. You reach in and rearrange it. |
| **[sos-beacon](https://github.com/ImmersiveFusion/sos-beacon)** | Listens to the **real** world. Not a miniature. |

Shoebox exports plain OTLP, so its output works with any OpenTelemetry backend,
DeepCube included.

## Status

Live at [shoebox.deepcube.ai](https://shoebox.deepcube.ai).
[chaos.deepcube.ai](https://chaos.deepcube.ai/) points at the same deployment.

Continuous integration (`.github/workflows/ci.yml`) builds and tests the API and the
editor on every pull request and every push to `main`. Deploys run from a release
pipeline outside this repository, which is why there is no Dockerfile here.

## Contributing

Contributions are welcome: more example scenarios (pure data), Mermaid syntax the parser
does not read yet, and anything that makes the output easier to read. Start with
[CONTRIBUTING.md](CONTRIBUTING.md), or
[open an issue](https://github.com/ImmersiveFusion/shoebox/issues).

To report a security problem, do not open an issue; follow the
[security policy](https://github.com/ImmersiveFusion/.github/blob/main/SECURITY.md).

## Connect

[Email](mailto:info@immersivefusion.com) |
[LinkedIn](https://www.linkedin.com/company/immersivefusion) |
[Discord](https://discord.gg/zevywnQp6K) |
[GitHub](https://github.com/immersivefusion) |
[YouTube](https://www.youtube.com/@immersivefusion)

## License

Apache License 2.0, see [LICENSE](LICENSE).

Copyright 2026 [ImmersiveFusion](https://immersivefusion.com)
