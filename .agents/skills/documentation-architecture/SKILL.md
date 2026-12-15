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
4. Use the implementation to verify claims and find missing steps. A check in
   code does not by itself create a new operator duty or a requirement to
   document the check. Establish which inputs and decisions the reader controls.
5. Identify authoritative homes for the procedures, lookup material and
   engineering explanations. Treat the current outline as evidence of what
   exists, without assuming it is the right order or division of work.

For new documentation, perform the same classification and verification for the
relevant scope. Reuse existing reference and engineering material rather than
repeating it in new procedural text.

## 3. Reconstruct each procedure from the task

An operational guide helps a person finish a task. Keep technical specifications
separate. For a rewrite, set aside the original prose after the audit. Shortening
one paragraph at a time tends to preserve the same interruptions.

1. Name the reader, starting conditions, intended outcome and observable sign
   of success. Give each routine task a recognizable entry point from the
   overview or the place the reader is likely to start.
2. Sketch the shortest complete, safe sequence from that starting point. Trace
   first-time setup, adoption of an existing installation, and routine changes
   separately. Branch where the action changes and rejoin at shared steps.
   A returning operator should be able to skip commissioning entirely.
3. Write the normal path in execution order. Show one supported way through.
   Keep mandatory safeguards in that path, including in any copyable command.
   Link directly to long guarded recipes, complex alternatives and parameter
   tables at the step where the reader needs them.
4. End with routine verification. Route failures to diagnosis and distinguish
   diagnosis from actions that change or restore state. Keep engineering
   qualification, fault injection and controlled recovery exercises outside
   routine checks. Make clear when separate acceptance is required.
5. Reconcile the original material against the new procedure. Account for
   each prerequisite, action, decision, safety constraint and expected result
   on every applicable path. Restore omissions at the point of use. Trace
   meaningful supporting detail to its new home and link it where useful.
   Resolve conflicts against evidence before discarding older guidance.

Challenge every paragraph. Does the reader need this to complete the current
task safely? If removing it leaves the next action, decision and verification
clear, relocate useful detail or remove repetition. Make the procedure as
concise as reasonably possible without imposing a word budget.

### Write for execution

- Give direct instructions. Describe system behavior only where it changes
  what to do or what to expect.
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

## 4. Consolidate without losing depth

Maintain one authoritative location for each substantive topic. Repeat a short
essential instruction or warning when necessary for a usable procedure; otherwise
link to the authoritative source. Consolidate overlapping explanations, not
necessarily entire documents.

Keep engineering documentation as detailed as its purpose warrants. Improve its
structure and accuracy instead of mechanically shortening it. Preserve meaningful
rationale, invariants, limitations, and edge cases. Do not turn it into a dumping
ground for obsolete text or duplicated prose.

Change an unsuitable structure even when it touches more files. Split documents
when distinct audiences, starting points or lengthy alternatives make a task
hard to find or follow. Reuse coherent sections where splitting would force
readers to navigate repeatedly. Preserve stable entry points and anchors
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

- Start at the actual entry point for each task, including adoption when
  supported. Can a reader identify prerequisites, follow the steps in order,
  see decisions and expected results, and stop at success without reading
  unrelated paths? From a failure, can they find the safe next action?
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
