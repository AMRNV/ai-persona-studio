# ADR-0006: Chat LLM — one OpenAI-compatible interface, provider chosen by test

- **Status:** Proposed (choice made after the Phase 0 comparison)
- **Date:** 2026-12-16

## Context
Persona chat needs adult roleplay; mainstream lab models often refuse it, and provider terms vary (phase-0 findings §4). Safety classification needs a reliable, strict model, which may be a different one.

## Decision
- `IChatModelProvider` with an **OpenAI-compatible** HTTP implementation (chat completions), configurable base URL, model and key per *role*: `PersonaChat`, `SafetyClassifier`, `Extraction` (canon/memory), `Judge` (evals).
- Phase 0 comparison, scored with the fan simulator (PRD §11.10) on quality, voice consistency, policy compliance and cost:
  - (a) **OpenRouter** with models whose **upstream provider** permits adult content for adult users;
  - (b) a **self-hosted open-weights model** (Apache-2.0 licensed) served by vLLM on the GPU provider (ADR-0004).
- Safety-critical checks never depend on the persona model behaving: deterministic rules + a separate classifier model.

## Consequences
- Switching providers is configuration, not code.
- Costs per role are tracked in `CostEntry`.
