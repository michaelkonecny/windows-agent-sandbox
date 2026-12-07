# sbx

## User docs

`README.md` and `docs/` are the user docs (see `specs/spec.md`, Documentation).

- Update them in the same commit as any user-visible change: CLI commands, options, output or messages; config keys, values or defaults; install steps; platform requirements; isolation behaviour; known limitations.
- Put the doc change in the commit that makes the behaviour real, not in the spec commit — docs describe what ships.
- Write docs from the spec and the code, never from memory.
- Touch only the pages the change affects; keep the rest as is.
- Add a page to `docs/` only for a new user task, and link it from `README.md` and the spec's Documentation list.
- Leave contributor material (build, tests, internals) out of the docs.
