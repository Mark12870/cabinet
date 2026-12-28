# sonible under Cabinet

What was measured while moving the d2d1-dcomp prefixes to a new runner (December 2026), so it can be
checked again when a runner changes.

## The runner

- **The prefix stays on `d2d1-dcomp-11.0-1386-p5`.** On `d2d1-dcomp-11.0-1653` every sonible editor
  opens behind a "License Error: Your trial has expired" dialog in a fresh prefix, on CI and locally,
  so it takes no input. The same plugins start their trial on 1386-p5. Running a prefix on 1653
  once leaves the trial expired after it moves back.
