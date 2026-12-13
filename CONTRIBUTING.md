# Contributing to Shoebox

Thanks for looking. Shoebox is a small system you can break: paste a Mermaid diagram,
break a call, fire one request, get real OpenTelemetry out. Bug reports, scenarios,
code and docs are all welcome.

## The one thing to keep in mind

**Shoebox is fully synthetic and stays that way.** There is no database, no cache, and
no real infrastructure behind it. The diagram is the whole state. That is what makes it
safe to hand to a stranger and cheap to run, and it is the property most worth
protecting.

So a change that introduces real persistence, real downstream services, or per-user
server-side state is going the wrong way, however useful it looks. If you want
something that needs one of those, open an issue first and let us talk about it before
you write anything.

## Building it

You need:

- the **.NET 10 SDK**, from [dotnet.microsoft.com/download](https://dotnet.microsoft.com/download);
- **Node.js 22.22.3 or later on the 22 line, 24.15.0 or later on the 24 line, or 26 and
  later**, the range the Angular 22 CLI accepts. CI uses Node 22.

```bash
git clone https://github.com/ImmersiveFusion/shoebox.git
cd shoebox

# API, on http://localhost:5168
dotnet restore src/Shoebox.sln
dotnet build   src/Shoebox.sln
dotnet run --project src/Shoebox.Api

# Editor, in a second terminal, on http://localhost:4200
npm --prefix src/Shoebox.Spa ci
npm --prefix src/Shoebox.Spa start
```

The editor's dev server forwards `/shoebox`, `/topology`, `/run` and `/otlp` to the API
(`src/Shoebox.Spa/proxy.conf.json`). Without it every request lands on the dev server
and nothing fires.

To check the API on its own, without the editor, use the script in the
[README example](README.md#example-drive-the-api-from-a-script).

## Running the tests

```bash
# API: NUnit, in tests/Shoebox.Api.UnitTests
dotnet test src/Shoebox.sln

# Editor: Vitest. The Mermaid rendering suite runs in headless Chromium,
# so install it once first.
cd src/Shoebox.Spa
npx playwright install chromium
npm test
npm run build -- --configuration production
```

The API suite covers the Mermaid parser, the topology runner, the queue shapes, share
links and the OTLP emit path. **If you change behaviour in `src/Shoebox.Api`, add or
update a test.** CI (`.github/workflows/ci.yml`) runs the same commands on every pull
request, so a red build is the first thing a reviewer will see.

## Sending telemetry somewhere real, locally

The OTLP endpoint and its API key are deliberately **not** in the repository.
`appsettings.json`, `appsettings.Development.json` and `launchSettings.json` are all
tracked, so a key in any of them is a key in the git history forever. Use user secrets
instead:

```bash
dotnet user-secrets --project src/Shoebox.Api set "Otlp:Endpoint" "<your-otlp-host>:443"
dotnet user-secrets --project src/Shoebox.Api set "Otlp:Headers"  "<header-name>=<your-key>"
```

The full steps are in
[Send Shoebox telemetry to your own backend](docs/how-to/send-telemetry-to-your-backend.md).

**Never put a real endpoint or key in a commit, a test fixture, or an issue.** If you
think you have committed one, say so immediately rather than quietly force-pushing;
see the [security policy](https://github.com/ImmersiveFusion/.github/blob/main/SECURITY.md).

## Where things live

| Path | What it is |
|---|---|
| `src/Shoebox.Api/Topology/` | Mermaid parsing and the topology model |
| `src/Shoebox.Api/Run/` | The runner that walks a topology for one request |
| `src/Shoebox.Api/Emit/` | OTLP export, the tracer pool and the messaging metrics |
| `src/Shoebox.Api/Share/` | Share links, which encode the diagram into the URL |
| `src/Shoebox.Api/Session/` | Per-session middleware and telemetry wiring |
| `src/Shoebox.Api/llms.txt` | The instructions served to agents at `/llms.txt` |
| `src/Shoebox.Spa/` | The Angular front end |
| `src/Shoebox.Spa/src/app/shoebox/examples.ts` | The example scenarios, pure data |
| `tests/Shoebox.Api.UnitTests/` | The API test suite |
| `docs/` | Reference, explanation and how-to guides |

## Things that will cost you an afternoon

**Never apply `transition-duration` to `*`.** A `prefers-reduced-motion` block
doing that reaches inside the rendered SVG, and Mermaid then lays the graph out
roughly forty times too large: nodes at the correct size but two thousand pixels
apart, so the whole diagram scales to hairlines and the pane looks blank. The rule
in `styles.scss` is scoped `*:not(svg):not(svg *)` for exactly this reason. Do not
simplify it back. Bisected: `animation-duration` and `animation-iteration-count`
are harmless, `transition-duration` alone does it.

**Decoration must never cost a render.** `decorate()` in `diagram-style.ts`
appends `classDef`, `class` and `linkStyle` to the source and is wrapped in a
try/catch that returns the original text. A styling bug must not present to the
user as a syntax error. It also bails out entirely if the diagram already contains
`classDef`, `style` or `linkStyle`, on the grounds that whoever wrote those has
opinions.

**Color carries meaning.** Teal is ours, violet is a third party (the one box you
cannot go and fix), magenta is only ever damage. Spend magenta on decoration and
the broken edge stops being the loudest thing on screen.

**Mermaid is lazy-loaded on purpose.** It is roughly a quarter of a megabyte and
blows the 500 kB budget when bundled. The distribution model is somebody clicking
a link in a forum thread, so the page paints first and the renderer arrives after.

**A run must not inherit ASP.NET's `Activity`.** ASP.NET leaves an unsampled `Activity`
on the request, and a parent-based sampler then drops every simulated span beneath it:
runs come back with zero spans while the hops and the notes look perfectly fine, which
reads like an exporter problem and is not one. `TopologyRunner` detaches from
`Activity.Current` before a run and restores it after. Do not simplify that away.

**A running instance locks the build output.** Any `Shoebox.Api` you left running holds
`src/Shoebox.Api/bin/`, and `dotnet build` or `dotnet test` then fails with MSB3027 rather
than with anything about your change. `dotnet msbuild -t:Compile` type-checks without
touching `bin/`; for anything that has to actually run, copy the project to a scratch
directory outside the tree.

Which leads to the rule worth more than the other six: **if the claim is about what the
telemetry contains, print the telemetry.** A session once went seven rounds reading code
for a defect that one pass of printing every emitted `service.name` found immediately.
`tests/Shoebox.Api.UnitTests/Run/QueueShapeDumpTests.cs` is where that lives now.
Extend it before reaching for a throwaway harness.

## Good places to start

- **Add a scenario.** The prebaked examples in `examples.ts` are the fastest way for a
  newcomer to see the whole pipeline, and a good scenario is a genuine contribution
  rather than a chore. Adding one must never require code; if a new scenario needs a
  code change, the design has gone wrong.
- **Improve the Mermaid parser's tolerance.** Real diagrams people paste are messier
  than the ones we wrote.
- **Anything labelled `good first issue`.**

## Pull requests

- Branch from `main`.
- Keep the change focused. One idea per pull request reviews faster than three.
- Say how you tested it. "Added a test" or "ran it against a local collector and
  checked the spans" both work; "did not test" is an acceptable answer, just say it.
- If you change behaviour that `docs/` or `src/Shoebox.Api/llms.txt` describes, update
  them in the same pull request.
- CI must be green.
- **Sign every commit** (see below). One unsigned commit blocks the merge.

## Commit signing and branch rules

`main` requires a **verified signature on every commit**, so a single unsigned commit
anywhere in your branch blocks the merge even after the change is approved. Commits made
in the GitHub web editor are signed automatically; commits pushed from your own machine
are not, unless you have set that up. If you already push over SSH, reuse that key:

```bash
git config --global gpg.format ssh
git config --global user.signingkey ~/.ssh/id_ed25519.pub
git config --global commit.gpgsign true
```

Then add that same public key to <https://github.com/settings/keys> a second time as a
**signing** key. `git log --show-signature -1` confirms it locally, and every commit in
the pull request should show a green **Verified** badge.

Already pushed something unsigned? `git rebase --exec 'git commit --amend --no-edit -S' main`
re-signs the branch, then force-push it with lease.

The rest of what `main` enforces: linear history (rebase onto `main`, do not merge it
into your branch), one approving review, all review threads resolved, and squash or
rebase merges only. A new push dismisses existing approvals, so batch your review fixes
into one push where you can.

The full version, including the GPG route, is in the
[organization contribution guide](https://github.com/ImmersiveFusion/.github/blob/main/CONTRIBUTING.md).

## Licence

Shoebox is Apache-2.0. By contributing you agree that your contribution is licensed
under the same terms.
