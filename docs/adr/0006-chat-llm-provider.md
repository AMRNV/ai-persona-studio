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

## Update 2026-12-29: Amazon Bedrock for safety review and drafting
Safety layer 2 and the character wizard use Amazon Bedrock (`ChatModels:Provider=Bedrock`, Converse API) through the app's existing AWS IAM user: no extra account or key, and prompts stay with the rest of the explicit content in AWS, never on Azure (ADR-0003). Models are `ca.` inference profiles, which route only between Canadian regions; the IAM policy (`infra/aws/gpu.yaml`) allows only Canadian regions and `ca.` profiles. Safety review: `ca.anthropic.claude-haiku-5-5`; drafting: `ca.anthropic.claude-sonnet-5-5` (Bicep parameters `safetyModel`, `draftingModel`). Persona chat (Phase 4) is still open: its model must allow adult conversation, which the Anthropic models' usage policy does not.

Same day: this AWS account isn't offered the Anthropic agreement on Bedrock yet (`agreementAvailability: NOT_AVAILABLE`), so both roles run on `meta.llama3-70b-instruct-v1:0`, on demand in ca-central-1 (prompts stay in Canada; Meta's licence doesn't stop it reading adult prompts). Amazon Nova Lite was rejected: its built-in content filters could refuse adult prompts, and safety layer 2 fails closed. Switch back to the Anthropic profiles when AWS grants access.

Later the same day: Llama 3 70B is marked Legacy and refused to accounts that haven't used it in 30 days (Mistral Large 2402 is equally old). Both roles now run on `ca.amazon.nova-lite-v1:0`, the only active model with a Canada-only profile available to this account. Risk: Nova's built-in moderation may refuse to read explicit prompts; safety layer 2 then fails closed, so NSFW generation is blocked rather than unchecked. Revisit when Anthropic access is granted, or if Canada-only routing is relaxed.

Then, at the operator's choice: Nova Lite's drafts weren't usable, so both roles run on `us.moonshotai.kimi-k3.1` until better Canada-only models are available. Text prompts are processed in US regions; images and all storage stay in Canada. The AWS stack's `BedrockUsRouting=true` parameter adds `us.` profiles to the app's permission; set it back to `false` when switching to a `ca.` profile. Reply limits are 2,000 tokens (safety) and 8,000 (drafting), since Kimi reasons before answering.
