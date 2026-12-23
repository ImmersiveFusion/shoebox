# Shoebox reference

The facts in one place: the diagram language, the HTTP API, configuration, limits and
the timed firing controls. For why things behave the way they do, read
[How Shoebox turns a diagram into telemetry](explanation.md).

## Diagram language

Plain Mermaid `flowchart`, read for meaning.

| You write | Shoebox reads |
|---|---|
| `api[Orders API]` | a service |
| `db[(Postgres)]` | a datastore |
| `q[[Job Queue]]` | a queue |
| `cache((Redis))` | a cache |
| `ext{{Stripe}}` | a third party |
| `worker[Worker x5]` | five replicas, load balanced |
| `worker[Worker #2]` | one named instance |
| `worker[Worker x5 rev2]` | a rollout that replaces every pod: new template hash, new pod names |
| `a -->\|broken\| b` | this call always fails |
| `a -->\|broken: wrong table\| b` | and this is why |
| `a -->\|broken on #3\| b` | only instance 3 fails |
| `q -->\|phantom\| b` | b never runs, so nothing consumes what q published |
| `a --> q` and `q --> a` | a cycle: runs, terminates, reported in `cyclicPods` |

### Arrow forms

| Form | Read as |
|---|---|
| `a --> b` | a call from a to b |
| `a --> b --> c` | a chain: two calls |
| `a -.-> b`, `a -. text .-> b` | a dotted arrow, read as a call |
| `a ==> b` | a thick arrow, read as a call |
| `a -- text --> b` | an inline label, read like `-->\|text\|` |
| `a --- b` | an undirected link, read left to right, and `notes` says so |

`subgraph`, `end`, `direction` and `style` lines are skipped without a note. An edge
that points at a subgraph becomes a service, and `notes` says so. A line is read whole
or not at all; a line that cannot be read becomes a note.

### Markers inside a label

| Marker | Meaning |
|---|---|
| `xN` | N replicas |
| `#N` | the Nth instance |
| `revN` | revision N; lowercase `rev` and a number, before or after `xN`. Leading zeros normalize (`rev02` is `rev2`). No marker is revision 0 |
| `broken on #N` | only instance N of the callee fails |

A label that ends in ` rev<digits>` is read as a marker, so `a[Payments rev2]` gets the
`service.name` `payments`. Write one marker per node; a second one stays in the name and
`notes` says so.

### Names

| Telemetry field | Built from |
|---|---|
| `service.name` | the label, slugified (`Orders API` is `orders-api`) |
| `messaging.destination.name` | the queue label, slugified (`orders.created` is `orders-created`) |
| `messaging.system` | the queue label if it names a broker (`q[[Kafka]]` is `kafka`), else `rabbitmq` |
| `service.instance.id` | `{service}-{templateHash}-{suffix}`, for example `orders-api-9fgkfp96z4-bh4ks` |
| `service.version` | the revision: `1.0.0` for revision 0, `1.2.0` for `rev2` |
| host (`server.address`) | the node id, never the label: `api.{namespace}.svc.cluster.local` |
| route (`http.route`) | `/` and the host's first label: `/api` |
| namespace | `sb-` and a hash of the shoebox id, or `default` for a run with no shoebox id |

An id that is already a DNS label (up to 63 lowercase letters, digits and single
hyphens) is used as it is. Any other id is lowercased, cut to fit if needed, and given an
eight-character suffix hashed from the id as written.

### HTTP span attributes

A call between two services is two spans.

| Span | Attributes |
|---|---|
| CLIENT (the caller) | `http.request.method` `GET`, `server.address`, `server.port` `8080`, `url.full`, `http.response.status_code` (`200`, or `500` with `error.type` and an error status when the callee failed) |
| SERVER (the callee) | `http.request.method` `GET`, `http.route`, `server.address`, `server.port` `8080`, `http.response.status_code` (`200`, or `500` when it failed) |

Both also carry `shoebox.id`, `service.instance.id` and `shoebox.pod.kind`. Every span
declares 100% sampling in its trace state (`ot=th:0`).

### Database call attributes

A call into a datastore is a CLIENT span on the caller named `SELECT {db.collection.name}`.

| Attribute | Value |
|---|---|
| `db.system.name` | `microsoft.sql_server` if the label says SQL Server, else `postgresql` |
| `db.namespace` | the datastore's `service.name` |
| `db.collection.name` | `dbo.{Entity}` (SQL Server) or `{entity}` in snake case (PostgreSQL), from the caller's name |
| `db.operation.name` | `SELECT` |
| `db.query.text` | the statement, changed to match the failure when the call is broken |
| `server.address` | the datastore's `service.name` |
| `server.port` | `1433` (SQL Server) or `5432` (PostgreSQL) |
| `db.response.status_code` | the error number, when the failure reason is one of the four below |

A broken call also sets the span status to error and adds an `exception` event with
the driver's exception type (`Microsoft.Data.SqlClient.SqlException` or
`Npgsql.PostgresException`), message and stack trace. The failure reason on the edge
label picks the error:

| Reason contains | SQL Server | PostgreSQL |
|---|---|---|
| `column` | `207` Invalid column name | `42703` column does not exist |
| `table`, `object` or `relation` | `208` Invalid object name | `42P01` relation does not exist |
| `syntax` | `102` Incorrect syntax near '=' | `42601` syntax error at or near "=" |
| `zero` | `8134` Divide by zero error encountered | `22012` division by zero |
| anything else | the reason as the message, no error number | the reason as the message, no error number |

A name in single quotes (`broken: wrong column 'Discount'`) is the column or table the
statement gets wrong; without one, the column is `Discount`.

## HTTP API

All bodies are JSON. The API listens on `http://localhost:5168` when run with the
default launch profile (`src/Shoebox.Api/Properties/launchSettings.json`).

| Verb | Path | Body | Returns |
|---|---|---|---|
| `POST` | `/shoebox` | none | `{"shoeboxId": "..."}` |
| `POST` | `/topology/parse` | `{"diagram": "..."}` | `pods`, `calls`, `entry`, `notes`, `cyclicPods`. Emits nothing |
| `POST` | `/run?shoeboxId=<id>` | `{"diagram": "...", "runIndex": 1}` | `runIndex`, `traceId`, `servedBy`, `spanCount`, `failedSpanCount`, `notes`, `hops`, `notTaken` |
| `POST` | `/share` | `{"diagram": "...", "shoeboxId": "..."}` | `url`, `tooLongForSomeClients`, `hint` |
| `GET` | `/otlp/status` | none | `configured`, `endpoint`, `metrics`, `hint` |
| `GET` | `/llms.txt` | none | the instructions for agents, as plain text |

`runIndex` picks the replica by round robin; a value of 0 or less is treated as 1.
`failedSpanCount` counts failed edges, not red spans.

`/run` and `/topology/parse` return `400` with a JSON body `{"error": "..."}` when a diagram
is over a size, node or edge limit (see [Limits](#limits)). The message names the limit that
was exceeded.

In the `Development` environment the API also serves Swagger UI at `/swagger`.

## Configuration

Read from any ASP.NET Core configuration source: `appsettings.json`, user secrets (in
`Development` only), or environment variables, where `:` becomes `__`.

| Setting | Environment variable | Default | Effect |
|---|---|---|---|
| `Otlp:Endpoint` | `Otlp__Endpoint` | empty | Where to export. A URL, or a bare `host:port`, which is assumed to be TLS. Malformed: the API refuses to start |
| `Otlp:Headers` | `Otlp__Headers` | empty | `key=value` pairs, comma-separated |
| `Otlp:Metrics` | `Otlp__Metrics` | on when an endpoint is set | `false`, `0`, `off` or `no` turns the messaging metrics off |
| `Otlp:MetricsMaxServices` | `Otlp__MetricsMaxServices` | `32` | Services that get messaging metrics |
| `Otlp:MetricsCardinalityLimit` | `Otlp__MetricsCardinalityLimit` | `20` | Attribute sets kept per metric per service |
| `Otlp:MetricsReservedServices` | `Otlp__MetricsReservedServices` | empty | Comma-separated services always given metrics, past the cap |

When `Otlp:Endpoint` and `Otlp:Headers` are empty, the standard variables are read:
`OTEL_EXPORTER_OTLP_TRACES_ENDPOINT`, then `OTEL_EXPORTER_OTLP_ENDPOINT`, and
`OTEL_EXPORTER_OTLP_HEADERS`. `OTEL_EXPORTER_OTLP_METRICS_ENDPOINT` sets a metrics-only
endpoint, used as given.

### Messaging metrics

| Metric | Unit |
|---|---|
| `messaging.client.sent.messages` | messages |
| `messaging.client.consumed.messages` | messages |
| `messaging.process.duration` | seconds, semconv buckets |

Attributes: `messaging.system`, `messaging.operation.name`, `messaging.destination.name`,
`error.type` on a failed span, and `messaging.consumer.group.name` on the consumer side.
Exported every 15 seconds, cumulatively, per service. Over gRPC the endpoint is used as
it is; over http/protobuf the path becomes `/v1/metrics`.

## Limits

| Limit | Value |
|---|---|
| Spans per run | 500 |
| Call depth per run | 32 |
| Pod positions checked for unique names | 256 |
| Share link length before a warning | about 8,000 characters |
| Diagram size accepted by `/run` and `/topology/parse` | 16 KB of UTF-8 (16,384 bytes) |
| Nodes in a diagram accepted by `/run` and `/topology/parse` | 100 |
| Edges in a diagram accepted by `/run` and `/topology/parse` | 300 |

### Rate limits

Enforced by the API. A rejected request gets `429` with a `Retry-After` header and a JSON
body that restates the limits.

| What | Limit |
|---|---|
| `POST /run` per shoebox | 20 in a row, then 12 a minute |
| `POST /run` per source address | 40 in a row, then 12 a minute, across every shoebox it mints |
| `POST /shoebox` per source address | 5, then one every 5 minutes |
| `POST /topology/parse` and `POST /share` per source address | 60 a minute |

## Timed firing

The **Keep firing** control under the play button fires the current diagram on a timer,
from the browser.

| Control | Values |
|---|---|
| Duration | 5, 15, 30, 60 or 120 minutes. Two hours is a hard ceiling |
| Interval | 5 to 60 seconds, default 5 |
| **+15 min** | adds 15 minutes, never leaving more than two hours to go |
| **Stop** | ends it |

Each tick sends the diagram as it is at that moment. A tick that comes due while the
previous run is still out is skipped, not queued. A `429` is shown and firing carries on
at the same pace. Leaving or reloading the page stops it; the server does not know it is
happening.
