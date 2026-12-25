# General rules

Apply to every change in this repository.

- **Tests are not negotiable.** Never weaken, skip or delete a test to make a change pass. If a test is wrong, say so and stop.
- **One acceptance criterion at a time.** Name its id in the commit message, for example `AC-08`.
- **The spec leads.** Behaviour that is not in `specs/` is a question, not a change. Raise it; do not build it.
- **The API contract** in `specs/api-contract.md` is shared. Changing it means changing that file in the same commit and telling the other side.
- **Secrets** never go in the repository. Add new variables to `.env.example` with a placeholder.
- **Dependencies.** Ask before adding a package. Say what it is for and what the alternative was.
- **Report what happened.** Give real test counts, including failures you did not expect. Never describe a check as done if it did not run.
- **Every change to `main` goes through a pull request** with the four CI checks green.
