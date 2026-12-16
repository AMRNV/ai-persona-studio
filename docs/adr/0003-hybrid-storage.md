# ADR-0003: Azure Blob for SFW, Amazon S3 for NSFW media and text

- **Status:** Accepted (AWS terms confirmation pending)
- **Date:** 2026-12-16

## Context
Azure's position on adult content is unclear (ADR-0002). AWS's AUP reportedly prohibits only illegal, harmful and obscene content (phase-0 findings §2).

## Decision
- `IMediaStore` with two implementations: **Azure Blob** (SFW) and **S3** (NSFW). `ISensitiveTextStore` stores NSFW text (prompts, captions, recipe templates, explicit memory facts, all Fanvue DM bodies) in S3; SQL keeps a pointer, hash, rating and safe summary.
- GPU jobs upload results directly to the right store via presigned URLs; browsers load NSFW images directly from S3. Unsure → S3.
- Local development: **Azurite** (Blob) and **MinIO** (S3 API).
- A third S3-compatible provider (Cloudflare R2, Backblaze B2) is a configuration change if AWS declines.

## Consequences
- Explicit content never lands on Azure storage.
- Two clouds to manage and two sets of credentials (AWS key kept in Key Vault, scoped to one bucket).
