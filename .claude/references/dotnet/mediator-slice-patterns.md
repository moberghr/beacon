---
description: Mediator vertical-slice patterns for CQRS handler design
globs: ["**/Handlers/**/*.cs", "**/Features/**/*.cs"]
alwaysApply: false
---
<!-- Customized by setup-bootstrap on 2026-05-04. Detected: no FluentValidation; inline validation + InvalidOperationException. -->

# Mediator Slice Patterns

Shared conventions for Moberg CQRS codebases. Beacon's mediator is Warp's (`Moberg.Warp.Mediator`, rules §2.1): handlers implement `HandleAsync`, and a request without a result is `IRequest<Unit>`.

## Structure

- Keep `Request`, `Response`, and `Handler` together when the project follows that pattern.
- Use `Command` and `Query` suffixes consistently.
- Match the folder layout used by neighboring slices.

## Behavior

- Handlers orchestrate application logic; they should not become dumping grounds for unrelated concerns.
- Validate requests inline in the handler. No FluentValidation in this repo — throw `InvalidOperationException` for business-rule violations.
- Keep side effects explicit. A handler's constructor only stores dependencies: the mediator constructs it before the authorization behaviour runs.

## Review Questions

- Does this slice match adjacent slices in naming and structure?
- Is validation present where the project expects it?
- Is the handler doing orchestration only, or has business logic leaked into the wrong layer?
