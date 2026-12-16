# ADR-0009: Authentication — ASP.NET Core Identity with mandatory TOTP 2-factor login

- **Status:** Accepted
- **Date:** 2026-12-16

## Context
Single operator, admin UI reachable from a phone, hosted on Azure but must also run locally. Entra ID adds Azure coupling for little gain.

## Decision
- ASP.NET Core Identity (EF Core stores in Azure SQL), cookie auth, **TOTP authenticator app required** before any page except login/2FA setup is reachable. Recovery codes generated at setup.
- First admin account is seeded from configuration (Key Vault in Azure, user-secrets locally); public registration is disabled.
- Webhook endpoints are separate, unauthenticated by cookie but **verified by signature** (Meta `X-Hub-Signature-256`, Fanvue as documented).
- Optional IP allowlist on the Container App ingress.

## Consequences
- No dependency on Entra; works offline locally.
- Lockout after repeated failures; all logins written to the audit log.
