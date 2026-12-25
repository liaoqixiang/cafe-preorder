# Feature name

One paragraph: who needs this and what goes wrong without it.

## Behaviour

What the system does, in plain sentences. Include the limits (sizes, times,
counts) and what happens at each edge: exactly at the limit, just over it,
and when a dependency is down.

## Contract changes

New or changed endpoints, payloads and error codes. Copy them into
`api-contract.md` in the same commit.

## Acceptance criteria

| ID | Criterion | Test |
|---|---|---|
| AC-NN | One observable outcome, phrased so a test can fail. | `Area_BehaviourInPlainWords` |

## Decisions

Open questions to settle while building, each to become a note in
`docs/decisions/`.

## Not in scope

What this feature deliberately leaves out.
