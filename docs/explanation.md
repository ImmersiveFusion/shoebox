# How Shoebox turns a diagram into telemetry

This page explains the choices behind Shoebox's output: why a run looks the way it
does, and what a backend reading it should be able to tell. The exact syntax, settings
and limits are in the [reference](reference.md).

## The diagram is the whole state

Shoebox is fully synthetic. There is no database, no cache and no real infrastructure
behind it. The diagram is the whole state, which is what makes it safe to hand to a
stranger and cheap to run.

Plain Mermaid is read for meaning. The shapes already map onto OpenTelemetry semantic
conventions, so nothing new has to be learned.

### Why the diagram lives in the URL fragment

A share link carries the diagram in the URL **fragment**, not the query string. That is
a privacy decision rather than tidiness: the pitch is "paste a diagram of your system",
so real internal service names land in these links, and a query string reaches server
logs, CDN logs and `Referer` headers. A fragment never leaves the browser.

### Read the notes

After a run, the dot flies the path the request actually took, arrows it never crossed
fade, and the run's **notes** appear under the result: a queue nothing consumed, a line
that could not be read, a cycle it did not go round twice. That panel is the only place
the run can tell you it did not match the diagram you drew. The trace looks complete
either way, so the notes are worth reading before believing the picture.

## A broken call into a database fails the way the database would

The diagram says what went wrong; the trace says it the way a driver does, so someone
who has never seen the diagram can name the query and the cause:

```mermaid
flowchart LR
  api[Orders API] -->|broken: wrong column 'Discount'| db[(SQL Server)]
```

The `SELECT dbo.Orders` client span is `ERROR` with `db.system.name`
`microsoft.sql_server`, `db.query.text`
`SELECT Id, Status, Total, Discount FROM dbo.Orders WHERE Id = @Id`,
`db.response.status_code` `207`, and an `exception` event carrying a
`Microsoft.Data.SqlClient.SqlException` with the message
`Invalid column name 'Discount'.` and a stack trace, plus `server.address`
`sql-server` and `server.port` `1433` (5432 for PostgreSQL). Every synchronous span
above it, up to the entry point, fails with the same message; the error stops at a
queue, because a publish succeeded once the broker took the message. A run's
`failedSpanCount` counts failed edges, not red spans, so this one reports 1 while
two spans are red. Leave out the quoted name and the column is
`Discount`. `wrong table`, `syntax error` and `division by zero` get their own
error numbers and statements, a label that does not say SQL Server gets the
PostgreSQL equivalents (`42703: column "discount" does not exist`), and any other
reason fails with the reason as the message. A healthy call to the same database
carries the statement it ran and stays green.

## A phantom is a dead consumer

A phantom is the same thing [Snowglobe](https://github.com/ImmersiveFusion/snowglobe)
means by it: *services you did not know you had, so the platform infers the missing
ones from the topology*.

It is not a failure. `-->|broken|` leaves a span with an error on it, which is
evidence. `-->|phantom|` leaves nothing: no span from that service, no span naming
it, no entry in served-by, and nothing downstream of it either. Every span in the
trace is green.

What makes it findable at all is the half that still happens. The producer
publishes normally and its span carries `messaging.destination.name`, and no
receive ever correlates to it. A backend can tell something ought to be consuming
that destination; the trace can only show you that nothing did. Put the consumer
back and the phantom disappears, which is the point.

### Which means a queue needs a far side

Draw `orders --> q[[Job Queue]]` and stop there, and the run publishes to a
destination nothing receives: the same telemetry a declared phantom produces, span for
span, so a backend reports it unconsumed without anyone having written the word. A
datastore may be the last thing in a diagram, because a trace only ever learns about
one from its caller. A queue may not, because the whole reason to draw a queue is what
happens on the other side. The run tells you when you have done it.

### The broker comes off the label

`q[[Kafka]]` publishes with `messaging.system = kafka`, and a label naming no broker
gets `rabbitmq`. That matters more than it looks: a reader keys a queue on (system,
destination) and often *labels* the node with the system, so a hardcoded one puts every
queue in your diagram on screen under the same name.

## Replicas are load balanced; separate arrows are fan-out

`q --> worker[Worker x5]` sends one request to *one* worker. Two arrows out of one node
call *both*.

## A revision is a redeploy

Pods are named the way a Kubernetes Deployment names them,
`{service}-{templateHash}-{suffix}`, for example `orders-api-9fgkfp96z4-bh4ks`.
The template hash is 10 characters and the suffix 5, both from the alphabet
Kubernetes uses for generated names, and both derived from SHA-256, so the same
diagram and run index name the same pods on every machine. This replaced the old
`{service}-{n}` ids, so a backend that saw a diagram before the change sees new
pod names for it now.

Names are stable within a revision: `x3` to `x5` keeps the first three pods' names
and adds two, and going back drops those two again, as a scale-out and scale-in
would. A revision is the other case, a rollout that replaces every pod of the
service. Add `rev<N>` to the label and the template hash changes, so every pod gets
a new name while `service.name` stays the same; other services keep theirs.

The `N` in `xN`, `#N` and `broken on #N` is a position, not part of any name:
`/topology/parse` returns each node's pod names in that order as `instanceIds`.
Within the first 256 positions two pods of one service never share a name: a
taken suffix is redrawn, as Kubernetes does. That is also how many names
`instanceIds` lists. A position above 256 (from `#300` or a large `xN`) is named
the same way but not checked against the others, so it can, very rarely, repeat.

For the overlap window of a rollout, draw both revisions as two nodes with the
same label, the way `[Worker #1]` and `[Worker #2]` are two pods of one service.
Each request reaches both, so pods from two template hashes emit in the same window
under one `orders-api`. That is mirrored traffic rather than a load balancer's
split, because a run is exactly one request; what it shows honestly is the thing a
backend has to get right, two pod sets of one service live at once.

Every pod also reports a `service.version`, read off the same marker. A redeploy is a
new release, so a backend that keeps version history shows each bump as one, and the
same diagram always reports the same versions.

To stage a scale, a redeploy or a rename against a backend, follow
[Stage a rename or a redeploy](how-to/stage-a-rename-or-redeploy.md).

## A relabel is a rename

A call from one service to another is two spans, as in a real system: a CLIENT span
under the caller naming the host it dialled, and a SERVER span under the callee, its
child, answering on the same host. The entry service's SERVER span carries its host
too.

The host comes from the node id, never the label, the way a Kubernetes Service keeps
its DNS name: node `api` answers on `api.{namespace}.svc.cluster.local`, route
`/api`. The namespace is the shoebox's. Everybody draws a node called `api`, so without
it two visitors sending to one backend would answer on the same address, and one of
them relabelling theirs would look like a rename of the other's. The shoebox id stays
in the page's address, so a reload keeps the namespace, and a new shoebox is a new one.

Within one diagram two ids can share a host only if one is literally written as the
other's suffixed form, or two suffixed ids draw the same of about 282 billion
suffixes. The route is the host's first label, suffix included, and is the same in
every namespace.

The namespace is exactly as private as the shoebox id. A share link carries the id, so
whoever opens it is in the same shoebox and the same namespace, which is what sharing a
shoebox means. A run sent with no id at all is in `default`, shared with every other
such run.

So keep the id and change the words of the label, leaving its `xN`, `revN` and `#N`
markers as they were, and the service is renamed: the old `service.name` goes quiet,
and a new one starts on the same address, with the same callers and the same
dependencies. What changes is exactly what is built from `service.name`: the pod names
(`service.instance.id`, since a pod is named after its service) and the SERVER span's
name (`orders-service handle`). Addresses, routes, ports, span kinds, parents, statuses
and every other attribute stay as they were. A new label that another node already has
is not a rename but a merge: two addresses under one `service.name`.

An address alone does not make two names one service: a shared ingress or a reused
host would merge things that are different. So a rename is usually recognised by
several things together, among them that the same callers moved from the old name to
the new one. A relabel alone does not change `service.version`.

Datastores, caches, third parties and queues are named by their labels, and a call
that fails outright (`broken`) is emitted with no address.

## A cycle is an architecture, not a mistake

Draw a pub/sub topic with arrows going both ways, `accounting --> topic` and
`topic --> accounting`, and a request can arrive back where it started. Shoebox runs
it. A trace is a tree and a topology is a graph, and the way one becomes the other is
that a request never visits the same pod twice on one causal path, exactly as a real
request does not. The walk therefore ends because it runs out of paths, not because it
hits a ceiling: nothing is capped and nothing is cut off. `notes` names the edges it
declined to take a second time, `/topology/parse` returns `cyclicPods`, and a run
returns `notTaken`: edges crossed nowhere at all, as `{from, to, reason}` on pod ids.
The editor fades those arrows and stops their traffic animation, so a run that walked
two thirds of a diagram no longer looks like one that walked all of it. It is usually
empty even for a cyclic diagram, because an arrow refused on one path is normally
crossed on another.

The rule is per *path*, not per run. A service called by two different callers still
runs twice, because those are two paths; a shared database appearing three times in one
trace is correct.

If the loop is the thing you meant to model, the two directions through a topic are
almost always two different events, `OrderPlaced` in and `AccountingCompleted` out.
Drawing them as two destinations removes the cycle and is the more faithful picture
anyway.

### The span budget is a backstop

There is a 500-span budget behind all of this, and it is a backstop rather than the
mechanism: path enumeration is factorial in the worst case, so a pathological mesh
can still be stopped. An honest diagram never reaches it. The Azure reference
architecture that first exposed all of this comes out at 57 spans.

A run cut by the budget, or by the depth limit of 32 calls, is cut at whole steps. A
call between services is emitted with both its spans or not at all, and so is a
publish to a queue that has a consumer drawn: the publish with its delivery, or
neither. Only steps made in full are in `hops`, so a cut never manufactures a call
nothing answered or a publish nothing received. (A `broken` call is still a call
nothing answered, because that is what it models.) When one span of budget is left,
the next such step no longer fits and the walk stops there, so a cut run can end one
span short of the budget. The note says which limit was hit and mentions a cycle only
when the diagram has one, and `notTaken` reports the edges the run stopped short of as
"not walked", distinct from edges no path reaches at all.

## Labels become telemetry names

A queue label goes through the same slugifier as a service name, so
`q[[orders.created]]` publishes to a destination called `orders-created`. Worth knowing
before you paste a real destination in and go looking for it in your backend.

Each simulated pod gets its own `TracerProvider` with a Resource carrying
`service.name`, `service.version` and `service.instance.id`, and its own
`ActivitySource`. That is the same pattern
[Snowglobe](https://github.com/ImmersiveFusion/snowglobe) runs at 28 services and
59 pods, so the shape of the output is proven rather than invented here.

## Where the telemetry goes

One destination per instance, decided at startup by whoever runs it. Snowglobe
takes `-endpoint` and `-headers` on the command line; Shoebox reads the same two
things from configuration, in the same two formats, so knowing one tool means
knowing the other. Jaeger, Tempo, Grafana, SigNoz, a Collector, or anything else that
speaks OTLP: no vendor name appears anywhere in the decision.

**Nothing configured is a supported state.** Runs still execute, they just do not
go anywhere, and the UI says so, because a person seeing no traces needs to tell an
unset endpoint from a broken diagram. What is *not* supported is a broken endpoint:
a malformed `Otlp:Endpoint` refuses to start rather than exporting nowhere quietly
for the life of the deployment.

**A visitor has no say in this and needs none.** Nothing about a run carries a
destination, so a request cannot redirect telemetry. Whoever is looking at a
deployed instance reads their traces in whatever backend that deployment is wired
to.

### Messaging metrics agree with the spans

The messaging metrics are derived from the spans: a publish is one sent message and a
consumer span is one delivery. Sent above consumed is exactly the messages whose
consumer did not run: a phantom or broken consumer, a queue with nothing drawn behind
it, and also a consumer the run did not reach: a span budget or depth cut, or a service
already on the causal path, which a real system would see as a second message that this
run does not model. The trace shows the same gap. A queue with two consumers delivers
each message to both, as a topic does, so compare sent with one consumer group's
consumed; summing consumed across groups counts the fan-out twice. Services export on
their own timers, so for up to an interval after a run, one side can lead the other.

The series belong to the instance, not to a visitor: they are per service name and
destination, cumulative for the life of the process, and two diagrams that use the same
names add up. They carry no `service.instance.id`, because replicas would multiply them.
Diagrams come from anyone, so two caps bound what they can mint. At most
`Otlp:MetricsMaxServices` services get metrics, each taking its slot on its first
message and keeping it until restart; any more still trace, and `GET /otlp/status`
counts the refusals (per pod that asked). An operator keeps the instance's own demo safe
from a stranger filling the cap first by listing its services in
`Otlp:MetricsReservedServices`, which are admitted past it. Each instrument keeps at
most `Otlp:MetricsCardinalityLimit` attribute sets per service, past which the SDK folds
new ones into a single overflow series. Worst case at the defaults is
32 x (21 + 21 + 21 x 17) = 12,768 series, counting each histogram's 17, plus the same
again for each reserved service; a typical demo diagram makes tens. That is arithmetic,
not yet measured against a live endpoint.

## Why runs are paced

One shared instance serves everybody, so runs are throttled. The burst is deliberate:
replica selection is round robin on `runIndex`, so seeing what `broken on #3` of five
does takes five runs, and a burst of twenty buys two of those back to back with spare.
The per-source layer exists because a shoebox id is minted by asking for one, so a
limit keyed on it alone is evaded by asking again, which is why minting has its own,
tighter budget that did not move when the run rate rose. The two guard different
things: a run costs emission, a mint costs nothing and is only limited because it is
the way around the run limit.

These numbers are priced against emission. A run used to be unbounded (one was
measured at 23,428 spans), which made the rate limits the only ceiling on what the
shared backend received. A run is now capped at 500 spans. A shipped example emits 6 to
9, and the Azure reference architecture 57, since a call between services is two spans.
Twelve a minute is one run every five seconds, the fastest timed firing goes, and the
address layer holds the same twelve so extra shoeboxes buy a bigger burst and nothing
more sustained. An hour flat out from one address is 760 runs: about 43,000 spans at the
Azure diagram's 57, and 380,000 if every run hit the cap.

This is politeness enforcement, not abuse defence. A distributed slam is a job for the
edge; this is what stops the ordinary way a public tool falls over, which is an agent
in a loop.

## How isolation works

One shared instance serves everyone. Isolation is logical, not provisioned: each
visitor gets a GUID `shoeboxId`, it rides OpenTelemetry Baggage onto every span as
`shoebox.id`, and per-shoebox state is held in memory and deliberately not
persisted.

That is a live demonstration of baggage propagation inside a tool for learning to
read telemetry, and it is also what makes a no-signup, no-install public tool
sustainable.

## Why the parser reads so much Mermaid

Models write Mermaid fluently, so the instructions they need are served rather than
assumed, at [`/llms.txt`](https://shoebox.deepcube.ai/llms.txt).

Writing those instructions found a real hole. A model writes far more Mermaid than the
parser used to read, and everything outside the subset became a note **while the run
still returned 200 with a trace id**: a green trace for a system nobody drew, which is
worse than a parse failure because a parse failure is visible. A real Azure reference
architecture, pasted unedited, came through as 6 of its 11 edges with 18 ignored lines
and its service names carrying the `n` from a `\n` escape.

The parser now reads chains, dotted, thick and inline-labelled arrows and undirected
links, and the same diagram comes through as 12 of 12. Lines that have no counterpart
in a trace (`subgraph`, `end`, `direction`, `style`) are skipped in silence. Two
judgements are reported rather than assumed: an undirected link is read left to right
*and says so in the notes*, and an edge pointing at a subgraph becomes a service *and
says so*. A line is all or nothing, because half a parsed line is how a diagram
silently becomes a different one.

`POST /topology/parse` is free, emits nothing, and is still the thing to call before
firing anything you did not write yourself.
