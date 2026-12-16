---
name: plugins-loop
description: Run the Plugins workflow and fix its flakes until every scenario passes on its first try. Use when asked to fix, rerun or stabilise the Plugins action.
---

# The Plugins loop

Each turn of the loop is one run and one batch of fixes. A run takes about 35 minutes, so the loop is only as fast
as the number of turns it needs.

1. Pull `main` with `git pull --ff-only`; the catalogue bot pushes to it.

2. Dispatch a run and wait for it in the background with `gh run watch <run> --exit-status`. `gh workflow run`
   prints the run's URL, which holds its id. Run one Plugins run at a time: two runs sign in to the same vendor
   accounts at once.

3. List every attempt that did not pass with `scripts/plugins-failures.sh <run>`, as `plugin-scenario` step 6
   describes. The step is done when every listed attempt has one of three causes, named from its message and the
   artifacts the script keeps:

   - **Vendor outage**: the vendor's server, site or mirror refused or failed. A skip that `VendorOutage` already
     recognised needs nothing. An outage that failed the run instead gets a rule, in `VendorOutage` or the browser
     wait, so the next one is skipped.
   - **Harness**: the scenario, the probe or the runtime itself went wrong.
   - **Cabinet**: the product failed, and a user would hit it too.

   Reproduce one locally, as that step describes, only when its artifacts cannot name its cause.

4. Fix every attempt of the run in one batch, each fix with the test or scenario that catches it regressing. Give
   the batch one review, and commit and push it together.

5. Go back to step 2 for the next run. The loop ends on a run in which every scenario passed on its first
   try; a skipped vendor outage does not count against it.

6. Remove the runs' artifacts from `~/.cache/cabinet-plugins/` and any local scenario homes.
