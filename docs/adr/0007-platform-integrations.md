# ADR-0007: Platform integrations — Fanvue (OAuth API + export mode), Instagram Graph API

- **Status:** Accepted (Fanvue operation list pending)
- **Date:** 2026-12-16

## Context
Fanvue has an OAuth 2.0 + PKCE API for creator apps (KYC required), but its available operations couldn't be confirmed (phase-0 findings §5). Instagram requires AI labels on photorealistic images from 2 Dec 2026, and its Messaging API only allows promotional replies inside a 24-hour window after the user's last message, with a mandatory human escalation path (§6).

## Decision
- `IPlatformAdapter` with capability flags. Platform send methods accept only `PolicyCleared<T>` (ADR-0008).
- **Fanvue:** adapter on OAuth 2.0 + PKCE (tokens in Key Vault, refresh handled by the worker); every capability the API lacks falls back to **export mode** (ready-to-post bundles + manual "mark as posted").
- **Instagram:** Graph API content publishing + Messaging API + webhooks.
  - Always AI-labelled, always C2PA-tagged, SFW only.
  - The messaging policy engine knows the **24-hour window**: no outbound message outside it (no proactive nudges, check-ins or win-backs on Instagram). The operator queue is the human escalation path.
- No browser automation, ever.

## Consequences
- v1 works even with zero Fanvue API access.
- Instagram growth nudges only happen during active conversations.
