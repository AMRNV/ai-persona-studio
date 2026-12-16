# ADR-0005: Image models and consistency stack (licence-safe)

- **Status:** Accepted (individual model licences checked at registration)
- **Date:** 2026-12-16
- **Changes:** PRD §7.2 (removes InstantID / IP-Adapter FaceID)

## Context
InstantID's checkpoints are research-only, and InsightFace face models (which InstantID and IP-Adapter FaceID depend on) are "for non-commercial research purposes only" (phase-0 findings §3). FLUX.1 [dev] needs a paid licence to run commercially.

## Decision
- **Base models:** SDXL 1.0 and SDXL-family fine-tunes whose licences allow commercial use (CreativeML Open RAIL++-M or more permissive). Every model and LoRA in the registry records its licence; the engine refuses to use a non-commercial model for published content.
- **FLUX.1 [dev]:** not used unless the Black Forest Labs self-hosted commercial licence is bought. FLUX.1 [schnell] may be evaluated once its licence is confirmed.
- **Consistency stack:**
  1. Character **LoRA** (trained on approved, engine-generated reference images) — main identity carrier; per body-composition phase where needed.
  2. **Plain IP-Adapter** (CLIP image encoder) with the character's references, for style/identity nudging — once its licence is confirmed.
  3. Prompt builder (fixed traits, appearance version, phase, outfit/location, negatives).
  4. **Inpainting** pass for tattoos and body marks using reference crops.
- **Face-similarity QC (v2):** requires a face-recognition model with a commercial licence (buy InsightFace's commercial licence, or pick an alternative). Not used until licensed.

## Consequences
- Slightly weaker face lock than InstantID; compensated by better LoRAs (more reference images, per-phase LoRAs).
- Licence tracking is part of the data model from day one.
