# ADR-0008: Ethics by construction — policy enforced by types

- **Status:** Accepted
- **Date:** 2026-12-16

## Context
PRD §13.4: copying the code from GitHub must not make it easy to run a predatory operation. Protections must be load-bearing, not settings.

## Decision
- `PersonaStudio.Safety` owns `PolicyCleared<T>` — a `sealed` class with an `internal` constructor. The only public way to obtain one is `WellbeingPolicyEngine.Evaluate…`, which returns either a cleared value or a refusal with reasons.
- Platform adapters, mass messaging and publishing accept only `PolicyCleared<OutboundMessage>`, `PolicyCleared<SalesOffer>` or `PolicyCleared<PublishRequest>`. No overload accepts raw text.
- No `IWellbeingPolicy` interface, no feature flag, no "disable" option. Configuration values are validated against hard-coded ceilings at startup (`SafetyLimits`); exceeding them fails startup.
- Prohibited-content lists, the minor-contact rule and dark-pattern detectors are compiled code in the Safety assembly.
- `PersonaStudio.ArchitectureTests` (NetArchTest) fails the build if anything outside Safety references `PolicyCleared<T>`'s internals or if Infrastructure adapters expose raw send methods.
- `InternalsVisibleTo` is granted **only** to `PersonaStudio.Safety.Tests`.

## Consequences
- Removing protections means rewriting the pipeline, adapters and tests.
- Honest limit: a determined person can still rewrite the code; distribution rules (no production adapters published, no licence) do the rest.
