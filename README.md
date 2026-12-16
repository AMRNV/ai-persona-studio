# Persona Studio

A single-operator engine for running several fictional, adult, AI-generated creator personas. It covers consistent image generation, scheduling and publishing, and in-character fan messaging with fan-wellbeing protections built in.

**Status:** Phase 1 (skeleton). See [`docs/PRD.md`](docs/PRD.md) for the product requirements and [`docs/adr`](docs/adr) for the decisions.

## Design philosophy: ethics by construction

The engine's long-term goal is for every fan to stop needing it. The code is built so that turning it predatory would take a rewrite, not a config change ([ADR-0008](docs/adr/0008-ethics-by-construction.md)):

- **One gate to the outside world.** Platform adapters only accept a `PolicyCleared<T>`. Only the wellbeing policy engine can create one, because its constructor is internal to the Safety assembly.
- **Configuration can only tighten.** Spending caps, offer frequency and protection periods are checked against compiled-in ceilings at start-up. A looser config fails to start.
- **Standing is owned by Safety.** Only the Safety assembly can mark a fan as protected, graduated or possibly a minor. There is no "unprotect" method.
- **Deterministic checks.** Banned-term, distress, possible-minor and dark-pattern detection never depend on an LLM behaving.
- **Architecture tests** fail the build if any of the above is weakened.

## Solution layout

```
src/
  PersonaStudio.Domain          Characters, appearance versions, trait tracks, content, fans, money. No dependencies.
  PersonaStudio.Safety          Wellbeing policy engine, spending caps, standing rules, detectors. Depends on Domain only.
  PersonaStudio.Application     Provider and platform abstractions, message dispatcher.
  PersonaStudio.Infrastructure  EF Core (Azure SQL), Azure Blob (SFW), S3 (NSFW media and text), providers, webhooks.
  PersonaStudio.Web             Blazor Server operator console. Single operator, mandatory TOTP 2FA.
  PersonaStudio.Worker          Background jobs.
tests/
  PersonaStudio.Domain.Tests
  PersonaStudio.Safety.Tests
  PersonaStudio.ArchitectureTests
infra/                          Bicep for Azure (see infra/README.md)
docs/                           PRD, research findings, ADRs
```

## Running locally

Requirements: .NET 10 SDK, and Docker for the full stack.

```bash
# Unit and architecture tests: no external services needed
dotnet test PersonaStudio.slnx

# Full stack: SQL Server, Azurite (Blob), MinIO (S3), web console and worker
cp .env.example .env    # optional: change the local-only defaults
docker compose up --build
# open http://localhost:8080 and sign in with OPERATOR_EMAIL / OPERATOR_INITIAL_PASSWORD
# you'll be asked to set up an authenticator app before anything else is reachable
```

To run the web project from your IDE instead, start only the `sqlserver` service with compose (`docker compose up sqlserver`). `appsettings.Development.json` points at it, and `Providers:Mode` stays `Mock`: fake image generation, fake chat, fake platforms and in-memory storage, so nothing leaves your machine. Set the operator account with user-secrets:

```bash
dotnet user-secrets --project src/PersonaStudio.Web set Operator:Email you@example.com
dotnet user-secrets --project src/PersonaStudio.Web set Operator:InitialPassword '<14+ characters, mixed case, digit, symbol>'
```

## Stack

.NET 10 · C# · Blazor (Interactive Server) · EF Core / Azure SQL · Azure Container Apps · Azure Blob, Queues, Key Vault and App Insights · Amazon S3 for NSFW content · ComfyUI on a pluggable GPU provider ([ADR-0004](docs/adr/0004-gpu-provider.md)).

## Licence

All rights reserved. The source is public for viewing only; no licence to use, copy or modify it is granted.
