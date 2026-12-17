# AGENTS.md

Instructions for coding agents working in this repository. The full project guide is [CLAUDE.md](CLAUDE.md); where the
two differ, follow the stricter rule.

## Never put real data in documentation

Every document an agent writes — `docs/`, `ROADMAP.md`, `CHANGELOG.md`, proposals, specs, comments in test fixtures,
commit messages and PR bodies — uses **generic, invented examples**, never data from a real system, person, vendor or
report. This covers: hostnames, URLs, bucket/storage names, IP addresses, entity, run, risk and finding ids taken from a
live NetRisk, assessment names tied to a real engagement, vendor/supplier names, report file names, test dates and counts
(documents, records, CVSS scores) that identify a real case, and any personal data.

Write "an application", "Supplier A", `app.example.com`, "N documents", "a high-severity finding" instead. A case that
prompted a feature may be described by its *shape* ("a public storage bucket exposing personal documents"), never by its
identity. Before finishing a document, grep it for the real names and ids you used while working and replace them. A
git-ignored document is not an exception: it can still be copied out.
