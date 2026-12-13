# Stage a rename or a redeploy

Use this to check that a backend keeps one node per service while a service scales,
redeploys and is renamed. Why each step produces the telemetry it does is explained in
[How Shoebox turns a diagram into telemetry](../explanation.md#a-revision-is-a-redeploy).

Before you start:

- Point Shoebox at the backend you are testing (see
  [Send Shoebox telemetry to your own backend](send-telemetry-to-your-backend.md)), or
  use the hosted instance at [shoebox.deepcube.ai](https://shoebox.deepcube.ai).
- Keep the same shoebox for the whole staging. A new shoebox is a new namespace, so
  every host changes with it.
- Fire from one browser tab, using **Keep firing** at a steady pace of every 5 to 10
  seconds. A gap from a second tab, or a rate limit, can make an old name look quiet
  before you have edited anything.

## Scale and redeploy

Fire the same diagram, edited in these steps. Leave each one running long enough for
your backend to show it.

1. `api[Orders API x2 rev1]`
2. `api[Orders API x4 rev1]`: two pods are added, the first two keep their names.
3. `api[Orders API x2 rev1]`: back to the first two names.
4. The overlap window of a rollout, both revisions live at once:

   ```mermaid
   flowchart LR
     gw[Gateway] --> old[Orders API x2 rev1]
     gw --> new[Orders API x2 rev2]
   ```

5. `api[Orders API x2 rev2]` alone: every old pod is gone, and `service.version` is now
   `1.2.0`.

## Rename

Rename a service that something calls. The entry point has no callers to compare, and
a service reached only through a queue answers with a CONSUMER span, which has no
address, so neither can read as a rename.

1. Start firing this diagram:

   ```mermaid
   flowchart LR
     web[Storefront] --> api[Orders API x2]
   ```

2. While it fires, change only the words of the label, keeping the node id `api` and
   any `xN`, `revN` and `#N` markers:

   ```mermaid
   flowchart LR
     web[Storefront] --> api[Orders Service x2]
   ```

The old `service.name` goes quiet and `orders-service` starts on the same address, with
the same callers. A run's spans last well under a second, so at this pace the old name's
last span ends before the new name's first one starts.

A relabel does not change `service.version`. To show a redeploy as well, bump the `rev`
marker as a separate step.
