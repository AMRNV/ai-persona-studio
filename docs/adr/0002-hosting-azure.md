# ADR-0002: Host on Azure Container Apps + Azure SQL; keep workers cloud-portable

- **Status:** Accepted (NSFW chat placement: Proposed, pending Microsoft confirmation)
- **Date:** 2026-12-16

## Context
The operator wants to learn and use Azure, on a very low budget. Microsoft's enterprise Product Terms AUP doesn't mention adult content, but Microsoft's consumer Digital Safety policy bans nudity and pornography, and it's unclear whether that applies to Azure (phase-0 findings §2). Explicit images and text are already kept off Azure (ADR-0003), but the chat worker processes explicit DM text in memory.

## Decision
- **Web** (Blazor admin UI + webhook endpoints) and **Worker** run as two containers on **Azure Container Apps** (consumption plan, worker scales to zero when idle).
- **Azure SQL Database** (free serverless offer) via EF Core; **Azure Storage Queues** for work items; **Key Vault** for secrets; **Application Insights** with sampling.
- The Worker is a plain .NET container with no Azure-only runtime dependencies (queue and storage clients sit behind interfaces). It can run on **AWS (ECS Fargate / App Runner)** as a second deployment. If Microsoft says explicit text may not pass through Azure, the Fanvue chat pipeline moves to an AWS-hosted worker instance by configuration, while everything else stays on Azure.
- **No Azure OpenAI** for persona chat (its Code of Conduct restricts erotic/companion chatbots).

## Consequences
- Near-zero hosting cost at v1 volume, using the free grants.
- Cold starts on the worker (acceptable: nothing in the pipeline is latency-critical except chat, which has human-like delays anyway).
- A second cloud deployment target may be needed later; Docker images and interfaces keep that cheap.
