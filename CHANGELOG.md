# Changelog

Notable changes to Shoebox. Releases up to and including 2.7.0 are described on the
[GitHub releases page](https://github.com/ImmersiveFusion/shoebox/releases). Below the
Unreleased section, this file records only the earlier changes that alter what a
backend sees from the same diagram; dates are those of the tagged commits.

## Unreleased

### Changed

- `/run` and `/topology/parse` refuse an oversized diagram with a 400 whose `error`
  message names the limit: over 16 KB of UTF-8, over 100 nodes, or over 300 edges. Before
  this, such a diagram was accepted and parsed in full, however large.

### Documentation

- The README is now a landing page: what Shoebox is and when to use it, a quick start,
  and a copy-and-paste API example.
- New `docs/` pages: a reference, an explanation of how a diagram becomes telemetry, and
  how-to guides for sending telemetry to your own backend and for staging a rename or a
  redeploy.
- CONTRIBUTING gives the Node.js versions the Angular CLI accepts and the editor's test
  commands.

## 2.5.0 (2026-10-07)

### Changed

- Pods are named the way a Kubernetes Deployment names them,
  `{service}-{templateHash}-{suffix}`, replacing the old `{service}-{n}` ids. A backend
  that saw a diagram before this release sees new pod names for it.

## 2.3.4 (2026-09-03)

### Changed

- The run rate limits are repriced against the span cap from 2.3.2. Before the cap a
  run was unbounded (one was measured at 23,428 spans), so the rate limits were the only
  ceiling on what a shared backend received.

## 2.3.2 (2026-09-03)

### Changed

- A diagram with a cycle runs to completion without revisiting a pod on one causal
  path, with a 500-span budget as a backstop.

## 2.1.0 (2026-08-29)

### Added

- The parser reads chains, dotted, thick and inline-labelled arrows and undirected
  links. Before, only `-->` was read and every other line became a note while the run
  still succeeded: a real Azure reference architecture came through as 6 of its 11
  edges with 18 lines ignored. It now comes through as 12 of 12.
- `/llms.txt`, the instructions for agents.
