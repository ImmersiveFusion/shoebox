# Send Shoebox telemetry to your own backend

Point a Shoebox instance at any OTLP endpoint: Jaeger, Tempo, Grafana, SigNoz, an
OpenTelemetry Collector, or anything else that speaks OTLP. Every setting is listed in
the [reference](../reference.md#configuration).

You need a running copy of Shoebox (see the [quick start](../../README.md#quick-start)),
your backend's OTLP endpoint, and any header it needs, such as an API key.

Every settings file in this repository is committed, `appsettings.json`,
`appsettings.Development.json` and `launchSettings.json` included, so never put a key
in any of them.

## On your machine: user secrets

User secrets live under your profile rather than the working tree, and are read in
`Development` only. From the repository root:

```bash
dotnet user-secrets --project src/Shoebox.Api set "Otlp:Endpoint" "<your-otlp-host>:443"
dotnet user-secrets --project src/Shoebox.Api set "Otlp:Headers"  "<header-name>=<your-key>"
```

A bare `host:port` is assumed to be TLS. Restart the API so it reads the new values.

`dotnet user-secrets --project src/Shoebox.Api list` shows what is set, and prints the
key in full, so mind who is looking.

## For a one-off run: environment variables

```bash
Otlp__Endpoint="<your-otlp-host>:443" Otlp__Headers="<header-name>=<your-key>" \
  dotnet run --project src/Shoebox.Api
```

This puts the key in shell history and in the process listing, so prefer user secrets
for anything you type twice. If the environment already sets
`OTEL_EXPORTER_OTLP_ENDPOINT` and `OTEL_EXPORTER_OTLP_HEADERS`, Shoebox reads those when
its own settings are empty, and you need nothing Shoebox-specific.

## On a deployment: application settings

Set `Otlp__Endpoint` and `Otlp__Headers` as application settings on the host. On Azure
App Service, an app setting named `Otlp__Endpoint` becomes `Otlp:Endpoint` with no code
involved.

## Confirm it landed

```bash
curl -s http://localhost:5168/otlp/status
```

`"configured": true` and your endpoint echoed back mean the exporter is on. The editor
shows the same thing next to the play button: "exporting to" and the endpoint, instead
of "No OTLP endpoint configured."

This does not mean the backend accepted anything. Export is best effort and a run does
not fail because the far end refused it, so fire a run and look in your backend for the
`traceId` it returned.

If the API refuses to start after you set an endpoint, the value is malformed: use a URL
such as `https://<your-otlp-host>:4317` or a bare `<your-otlp-host>:443`.
