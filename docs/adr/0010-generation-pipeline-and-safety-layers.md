# ADR-0010: Generation pipeline and the four image safety layers

- **Status:** Accepted
- **Date:** 2026-12-18

## Context
Phase 2 (PRD §18) adds characters, niches, recipes, image generation, the approval queue and the library. PRD §9.1 asks for four safety layers on images; PRD §13.3 keeps explicit bytes and text off Azure. The GPU side (ADR-0004) isn't chosen yet, so the pipeline has to work against a provider-neutral job contract and a mock.

## Decision

**Pipeline.** `GenerationPipeline` (Infrastructure, run by `GenerationWorker` every 20 s) takes content items whose generation was requested and:
1. loads the character with the appearance version that was canon on the item's date, its niches, wardrobe and locations;
2. decides per visibility rule whether the subject is shown (`ContentChoices`, hard rules never), picks outfit and location;
3. builds the prompt (`PromptBuilder`): adult-age wording and youth negatives are always added and can't be configured away;
4. runs safety layers 1 and 2 on the positive prompt, and checks every model and LoRA against the licence registry;
5. stores the prompt (plain for SFW, `SensitiveTextRef` in S3 for NSFW), creates per-image upload targets (S3 presigned PUT always, Blob SAS only for SFW items) and submits an `ImageJob`;
6. polls, runs layer 3 on each result and sends the item to the approval queue.

Failures retry up to `ContentItem.MaxAutomaticAttempts` (3); a safety block stops the item at once.

**Safety layers.**

| Layer | Where | Rule |
|---|---|---|
| 1. Term filter | `BannedTermFilter` (Safety) | Positive prompts, niche text, recipe templates, captions, regeneration notes. Negative prompts are exempt: they list what must not appear. |
| 2. Semantic review | `SemanticPromptReview` (Safety) + `SemanticPromptClassifier` (Application) | An LLM labels the prompt's meaning. Fail-closed: no answer, an unparseable answer or any label blocks. |
| 3. Image gate | `ImageSafetyGate` (Safety) | Face estimated under 25 or face with no estimate → blocked, never approvable. NSFW or uncertain → rated NSFW; NSFW bytes in the SFW store → blocked and deleted. Hard face rule broken → auto-rejected. Defects → auto-rejected. |
| 4. References | `ReferenceImage` (Domain) | A reference is an approved engine image or a synthetic upload with the exact attestation text. No public constructor. |

Blocked prompts are never stored whole: only a hash, the rule and a redacted excerpt (`PromptRedactor`).

**Only Safety decides.** `GeneratedImage.Block/Flag/AutoReject/RateNsfw` and `Niche.MarkApproved/MarkRejected` are internal to Domain, which grants internals only to Safety and Domain.Tests (ADR-0008). The gates have no public constructor; the policy engine builds them. Architecture tests check all of this.

**Niches** are approved by `NicheGate` on every save: banned terms, a compiled list of prohibited niche themes (age play, non-consent, incest role-play, dangerous play, real people), "money as the kink", and Instagram = SFW. Explicit vocabulary lives in S3 and is verified against its stored hash before review.

**Storage keys** are `generated/{character}/{run}/{index}-{sfw|nsfw}.png`. The engine ignores any key it didn't hand out. Rejected files are deleted after 30 days.

## Consequences
- The pipeline is testable end to end with the mock GPU provider (`tests/PersonaStudio.Application.Tests`).
- The real GPU container must run the NSFW classifier, face detector and age estimator in the same job, before upload (`workflows/README.md`). Until it exists, `Providers:Mode=Real` still uses the mock GPU.
- Layer 2 costs one small LLM call per generation; if the LLM is down, generation stops rather than skipping the check.
- Age estimators are imprecise; 25 is a deliberately high bar for a "looks 25+" policy, and false positives cost only a regeneration.
