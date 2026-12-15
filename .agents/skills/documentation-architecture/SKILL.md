---
name: documentation-architecture
description: >-
  Write, audit, consolidate, or restructure repository documentation, including
  README files, setup, initialization, deployment, upgrade and maintenance
  guides, runbooks, configuration references, architecture and design decisions.
  Use when documentation is verbose, difficult to follow, duplicative, outdated,
  or mixes operational instructions with implementation details. Separate content
  by audience and purpose while preserving useful technical depth and verifying
  documentation against the implementation. Also apply when making substantive
  additions to existing repository documentation.
---

# Documentation architecture

Be concise where the reader needs to act. Be comprehensive where the reader needs
to understand. Decide where information belongs before rewriting it. Do not
confuse brevity with quality or comprehensiveness with usefulness.

## 1. Classify content by its purpose

| Category | Purpose and content |
| --- | --- |
| Overview | Project purpose, essential requirements, and entry points into documentation. Keep the README navigable. |
| Operational procedure | Prerequisites, required inputs, ordered actions, decisions, warnings, expected results, verification, and recovery entry points. |
| Technical reference | Configuration keys and defaults, commands and parameters, permissions, supported values, interfaces, contracts, diagnostics, and error codes. Organize for lookup. |
| Engineering documentation | Architecture, design rationale, internal behavior, invariants, state transitions, security and correctness guarantees, failure modes, tradeoffs, and testing strategy. Preserve substantive detail. |
| History | Relevant release history, migration records, and superseded decisions. Clearly distinguish past behavior from current instructions. |

For each substantive passage, ask who needs it, when they need it, whether it
changes their immediate action or decision, and whether it is already documented.

- Keep an operational requirement, actionable warning, or consequence where the
  operator needs it. Include a brief reason if it helps the operator make a
  correct choice.
- Move details about options, contracts, and requirements into reference material
  when they are not necessary to follow the normal procedure.
- Move meaningful design and implementation explanations into engineering
  documentation. Do not delete them merely because they are too detailed for a
  setup or deployment guide. Engineering documentation may be comprehensive.
- Remove obsolete instructions, duplicate explanations, and genuinely irrelevant
  material. Retain useful historical context separately when warranted.

## 2. Audit before changing existing documentation

1. Inventory relevant human-facing documents and existing navigation. Respect
   repository conventions, instructions, generated files, and external contracts.
2. Identify each document's audience and purpose. Find overlapping, misplaced,
   obsolete, conflicting, and missing information.
3. Inspect relevant source, configuration templates, scripts, workflows, and
   tests to establish current supported behavior. Distinguish what the code
   enforces from operational policy, intended guarantees, and observed live
   results. Do not infer unsupported facts from tests alone.
4. Determine authoritative locations for major topics and decide what to retain,
   relocate, consolidate, remove, or clarify. Preserve meaningful technical
   content as well as operational requirements.
5. Make the documentation changes. Prefer existing suitable documents over new
   files; do not impose a universal folder structure. Keep scope proportional
   to the requested task and project complexity.

For new documentation, perform the same classification and verification for the
relevant scope. Reuse existing reference and engineering material rather than
repeating it in new procedural text.

## 3. Write operational guides for the person performing the task

- Lead with the action. Write direct, imperative instructions in execution order.
- Make the normal supported path easy to identify and follow end to end. Separate
  first-time setup or initialization from recurring deployment and maintenance.
- Identify where commands run, who runs them, required privileges and inputs,
  and what must already be in place. Clearly distinguish required and optional
  steps; mark placeholders and explain how to obtain the actual values.
- Prefer complete, executable commands over scattered fragments when practical.
  Give concrete expected results and the verification needed before proceeding.
- Include essential choices, constraints, security requirements, compatibility
  requirements, and warnings at the relevant step. State any prerequisites for
  safe retries, recovery, or destructive operations.
- Put exceptional paths in clearly labeled sections or troubleshooting and
  recovery documents. Link to them at relevant decision or failure points.
- Keep routine guides independently followable. Link to focused reference
  material for lookup when needed; never require readers to study engineering
  explanations before performing a routine operation.
- Avoid lengthy implementation narratives, review history, exhaustive validation
  internals, hypothetical failure catalogs, repeated guarantees, and line-by-line
  explanations of scripts in procedural documentation. Preserve valuable technical
  explanations in a suitable engineering document instead.

Example: a guide can say "Run Initialize for the target environment. Confirm that
the required directories exist and the site is stopped. Set the pool credentials
in IIS Manager." Detailed filesystem separation rationale, identity checks,
transaction boundaries, and initialization state transitions belong in a reference
or engineering document, unless they change the operator's next action. Verify
the actual procedure before using this pattern.

## 4. Consolidate without losing depth

Maintain one authoritative location for each substantive topic. Repeat a short
essential instruction or warning when necessary for a usable procedure; otherwise
link to the authoritative source. Consolidate overlapping explanations, not
necessarily entire documents.

Keep engineering documentation as detailed as its purpose warrants. Improve its
structure and accuracy instead of mechanically shortening it. Preserve meaningful
rationale, invariants, limitations, and edge cases. Do not turn it into a dumping
ground for obsolete text or duplicated prose.

Prefer a small number of coherent documents to a collection of tiny files that
force readers to navigate repeatedly. Preserve stable entry points and anchors
where reasonable; update inbound links and navigation when moving content. Do
not set arbitrary word-count, file-count, or line-count targets.

## 5. Verify and review

Check changed commands, paths, configuration keys, workflow names, parameters,
prerequisites, expected results, and technical claims against the implementation
and applicable repository policy. Preserve existing documented support and
security boundaries unless evidence warrants a correction. Flag unresolved
contradictions, uncertain live behavior, or policy questions explicitly rather
than silently choosing an interpretation.

Do not run live deployment, destructive, or production-affecting operations merely
to validate documentation. Do not change application code, configuration behavior,
or workflow behavior to simplify the documentation. Report separately any actual
implementation defect found.

Before finishing, walk the resulting documentation as an operator performing
first-time setup, routine deployment, and failure recovery, and as a maintainer
investigating implementation behavior. For narrower tasks, use the applicable
perspectives. Check that:

- The next action and expected result are apparent at each step.
- No mandatory step, prerequisite, security requirement, or recovery constraint
  was lost or weakened.
- Useful technical explanations remain accurate and discoverable.
- Duplicate or conflicting instructions are resolved; remaining uncertainty is
  explicit.
- Relative links, moved anchors, README navigation, and references are valid.
- The scope and structure are proportional to the project.

Compare the original and revised documents to detect accidentally lost details.
Treat an incorrect procedure, missing requirement, unsupported claim, broken
critical navigation path, or loss of meaningful engineering detail as a defect,
not an acceptable tradeoff for brevity.

## 6. Report the outcome

In the task report or PR description, summarize the resulting structure, major
content relocations and destinations, substantive removals and their reasons,
verification performed, and unresolved uncertainties. Report word counts only
as supporting evidence; prioritize usability, accuracy, and preservation of
useful information. Do not add a permanent refactoring diary to the repository.
