# ADR-0001: Record architecture decisions

- **Status:** Accepted
- **Date:** 2026-12-16

## Context
Persona Studio is a learn-on-the-job portfolio project that also runs a real business. Decisions need to be explainable later, to the operator, to reviewers and to future contributors.

## Decision
Record significant decisions as short ADRs in `docs/adr/`, numbered `NNNN-title.md`, using the format: Status, Date, Context, Decision, Consequences. Decisions that depend on unverified provider terms are marked **Proposed** until confirmed (see `docs/phase-0-findings.md` §9).

## Consequences
- Every major choice has a written reason and a list of trade-offs.
- Superseded ADRs are kept and linked from their replacement, never deleted.
