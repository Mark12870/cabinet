using System.Text.RegularExpressions;
using Cabinet.Core;

namespace Cabinet.Core.Tests;

public class WorkflowTests
{
    private static readonly string[] Ci = Repo.Lines(".github/workflows/ci.yml");
    private static readonly string[] Candidate = Repo.Lines(".github/workflows/catalogue-candidate.yml");
    private static readonly string[] Runtime = Repo.Lines(".github/workflows/runtime.yml");
    private static readonly string[] Checks = Repo.Lines(".github/workflows/checks.yml");
    private static readonly string[] Publish = Repo.Lines(".github/workflows/publish.yml");
    private static readonly string[] Plugins = Repo.Lines(".github/workflows/plugins.yml");
    private static readonly string[] Fixtures = Repo.Lines(".github/workflows/fixtures.yml");
    private static readonly string[] Build = Repo.Lines(".github/workflows/build.yml");
    private static readonly string Driver = Repo.Read("scripts/runtime-ci.sh");
    private static readonly string[] Redistributable = ["GPL-3.0", "LGPL-3.0"];

    [Fact]
    public void EveryRuntimeContainerIsTheSameComputerToVendorLicensingUnlessItsShardAsksForAFreshOne()
    {
        var fixtures = Assert.Single(Fixtures, line => line.Contains("docker run "));
        var runtime = Assert.Single(Runtime, line => line.Contains("docker run "));

        Assert.Contains("--hostname ci --mac-address 02:00:00:ca:b1:01 ", fixtures, StringComparison.Ordinal);
        Assert.Contains("--hostname \"${host}\" --mac-address \"${mac}\" ", runtime, StringComparison.Ordinal);
        Assert.Contains("          host=ci", Runtime);
        Assert.Contains("          mac=02:00:00:ca:b1:01", Runtime);
        Assert.Contains("          if [ \"${MACHINE}\" = fresh ]; then", Runtime);
        Assert.Contains("      machine: ${{ matrix.machine }}", Plugins);
    }

    [Fact]
    public void EveryScenarioSecretIsDescribedWithTheTestAccounts()
    {
        var written = Regex.Matches(Driver, "([A-Z_]+)=%s").Select(match => match.Groups[1].Value).Order();
        var described = Repo.Lines("docs/TEST-ACCOUNTS.md")
            .Select(line => Regex.Match(line, "^\\| `([A-Z_]+)` \\|"))
            .Where(match => match.Success)
            .Select(match => match.Groups[1].Value)
            .Order();

        Assert.Equal(written, described);
    }

    [Fact]
    public void ARuntimeFailureHoldsTheRelease()
    {
        var publish = Job(Ci, "publish");

        Assert.Contains(publish, line => Names(line, "needs") && line.Contains("runtime"));
        Assert.Contains(publish, line => line.Contains("needs.runtime.result == 'success'"));
    }

    [Fact]
    public void TheRuntimeSuiteRunsOnEveryPushToMainAgainstTheBuiltArtifact()
    {
        var caller = Job(Ci, "runtime");
        var runtime = Job(Runtime, "runtime");

        Assert.Contains(caller, line => line.Contains("github.ref == 'refs/heads/main'"));
        Assert.Contains(caller, line => line.Contains("uses: ./.github/workflows/runtime.yml"));
        Assert.Contains(runtime, line => line.Contains("name: repo"));
        Assert.Contains(runtime, line => line.Contains("Wait for the built Cabinet"));
    }

    [Fact]
    public void TheWorkflowReachesTheRuntimeSuiteOnlyThroughItsOwnScript()
    {
        var lines = Directory.EnumerateFiles(Repo.Path(".github/workflows"), "*.yml")
            .SelectMany(File.ReadLines)
            .ToList();

        Assert.Contains(Runtime, line => line.Contains("runtime-ci.sh test"));
        Assert.DoesNotContain(lines, line => line.Contains("dotnet test"));
        Assert.DoesNotContain(
            lines,
            line => line.Contains("setup-runtime-tests.sh") && !line.Contains("hashFiles("));
    }

    [Fact]
    public void TheImageIsStrippedBeforeItIsPublished()
    {
        var stripped = Array.FindIndex(Fixtures, line => line.Contains("runtime-ci.sh clean"));
        var published = Array.FindIndex(Fixtures, line => line.Contains("skopeo copy"));

        Assert.True(stripped >= 0, "the workflow publishes an image it never strips");
        Assert.True(published > stripped, "the workflow pushes the image before stripping it");
        Assert.DoesNotContain(Runtime, line => line.Contains("skopeo copy") || line.Contains("docker commit"));
    }

    [Fact]
    public void TheImageNameIsLowercasedRatherThanInterpolated()
    {
        Assert.All(new[] { Runtime, Fixtures }, workflow =>
        {
            Assert.DoesNotContain(workflow, line => line.Contains("ghcr.io/${{"));
            Assert.Contains(workflow, line => line.Contains("IMAGE=ghcr.io/${owner,,}"));
        });
    }

    [Fact]
    public void AReleaseDoesNotWaitForTheFixtureImage()
    {
        var publish = Job(Ci, "publish");
        var fixtures = Job(Ci, "fixtures");

        Assert.DoesNotContain(publish, line => Names(line, "needs") && line.Contains("fixtures"));
        Assert.Contains(fixtures, line => line.Contains("uses: ./.github/workflows/fixtures.yml"));
        Assert.Contains(fixtures, line => line.Trim() == "packages: write");
        Assert.Contains(Job(Ci, "runtime"), line => line.Trim() == "packages: read");
    }

    [Fact]
    public void TheBuildCacheIsKeyedOnEveryBuildInputsCommitAndFailsWhenItGoesStale()
    {
        var build = Job(Build, "build");

        Assert.Contains(build, line => line.Contains("{ echo \"${digest}\"; for ref in ${BUILD_REFS}; do flatpak info --show-commit \"${ref}\"; done; } |", StringComparison.Ordinal));
        Assert.Contains(build, line => line.Contains("flatpak-builder-${{ steps.inputs.outputs.refs }}-${{ hashFiles(", StringComparison.Ordinal));
        Assert.Contains(build, line => line.Trim() == "restore-keys: flatpak-builder-${{ steps.inputs.outputs.refs }}-");
        Assert.Contains(build, line => line.Trim() == "if: steps.cache.outputs.cache-hit == 'true'");
        Assert.Contains(build, line => line.Contains("grep -q '^Building module yabridge ' build.log", StringComparison.Ordinal));
    }

    [Fact]
    public void ThePluginScenariosRunInShardsDealtFromTheLastRunsTimings()
    {
        var plan = Job(Plugins, "plan");
        var runtime = Job(Plugins, "runtime");

        Assert.Contains(plan, line => line.Contains("scenario-shards previous", StringComparison.Ordinal));
        Assert.Contains(plan, line => line.Contains("find previous -name runtime.trx | grep -q . && break", StringComparison.Ordinal));
        Assert.Contains(runtime, line => line.Trim() == "include: ${{ fromJSON(needs.plan.outputs.shards) }}");
        Assert.Contains(runtime, line => line.Trim() == "scenarios: ${{ matrix.classes }}");
        Assert.Contains(runtime, line => line.Trim() == "artifact_name: runtime-${{ matrix.shard }}");
        Assert.Contains(Job(Plugins, "diagnose"), line => line.Trim() == "pattern: runtime-*");
        Assert.Contains(Runtime, line => line.Contains("CABINET_RUNTIME_CLASSES=\"${SCENARIOS}\"", StringComparison.Ordinal));
        Assert.Contains("read -ra classes <<< \"$CABINET_RUNTIME_CLASSES\"", Driver, StringComparison.Ordinal);
    }

    [Fact]
    public void FullPluginScenariosRunOnTheScheduleAndCandidatesUseTheirOwnScenario()
    {
        const string scenarios = "Cabinet.Runtime.Tests.Scenarios";

        Assert.Contains(Plugins, line => line.Trim() == "suite: scenarios");
        Assert.Contains(Plugins, line => line.Trim() == "schedule:");
        Assert.DoesNotContain(Plugins, line => line.Trim() is "push:" or "pull_request:");
        Assert.Contains(Job(Candidate, "candidate-runtime"), line => line.Trim() == "suite: scenarios");
        Assert.Contains($"general) filter=(--filter-not-namespace {scenarios}", Driver, StringComparison.Ordinal);
        Assert.Contains($"scenarios) filter=(--filter-namespace {scenarios})", Driver, StringComparison.Ordinal);
        Assert.All(
            Directory.EnumerateFiles(Repo.Path("tests/Cabinet.Runtime.Tests/Scenarios"), "*.cs"),
            file => Assert.Contains($"namespace {scenarios};", File.ReadAllText(file), StringComparison.Ordinal));
    }

    [Fact]
    public void OnlyAFailedPluginRunsDiagnosisHoldsTheModelKey()
    {
        var diagnose = Job(Plugins, "diagnose");

        Assert.Contains(diagnose, line => line.Trim() == "if: failure()");
        Assert.Single(Plugins, line => line.Contains("secrets.GROQ_API_KEY", StringComparison.Ordinal));
        Assert.Contains(diagnose, line => line.Contains("secrets.GROQ_API_KEY", StringComparison.Ordinal));
        Assert.DoesNotContain(Runtime, line => line.Contains("GROQ", StringComparison.Ordinal));
        Assert.DoesNotContain("GROQ", Driver, StringComparison.Ordinal);
    }

    [Fact]
    public void ThePluginDiagnosisGoesToTheWorkflowSummaryAndEmailWithoutIssues()
    {
        var diagnose = string.Join('\n', Job(Plugins, "diagnose"));

        Assert.Contains("echo '## AI summary'", diagnose, StringComparison.Ordinal);
        Assert.Contains("cat diagnosis.md >> \"${GITHUB_STEP_SUMMARY}\"", diagnose, StringComparison.Ordinal);
        Assert.Contains("scripts/email-diagnosis.sh diagnosis.md", diagnose, StringComparison.Ordinal);
        Assert.Contains("name: diagnosis\n          path: diagnosis.md", diagnose, StringComparison.Ordinal);
        Assert.DoesNotContain(Plugins, line => line.Contains("gh issue", StringComparison.Ordinal));
        Assert.DoesNotContain(Plugins, line => line.Trim() == "issues: write");
    }

    [Theory]
    [InlineData("SMTP_HOST", "vars.SMTP_HOST || 'smtp.agentmail.to'")]
    [InlineData("SMTP_PORT", "vars.SMTP_PORT || '465'")]
    [InlineData("SMTP_USERNAME", "secrets.SMTP_USERNAME")]
    [InlineData("SMTP_PASSWORD", "secrets.SMTP_PASSWORD")]
    [InlineData("SMTP_TO", "secrets.SMTP_TO || vars.SMTP_TO")]
    public void OnlyTheDiagnosisEmailStepReceivesMailConfiguration(string name, string value)
    {
        var steps = string.Join('\n', Job(Plugins, "diagnose")).Split("\n      - ", StringSplitOptions.None);

        var email = Assert.Single(steps, step => step.Contains($"{name}:", StringComparison.Ordinal));
        Assert.Contains("name: Email the full diagnosis", email, StringComparison.Ordinal);
        Assert.Contains($"{name}: ${{{{ {value} }}}}", email, StringComparison.Ordinal);
        Assert.DoesNotContain(Runtime, line => line.Contains(name, StringComparison.Ordinal));
        Assert.DoesNotContain(name, Driver, StringComparison.Ordinal);
    }

    [Fact]
    public void PatchProbesRemainLocalAndOutsideTheCiSuites()
    {
        const string probes = "Cabinet.Runtime.Tests.Patches";

        var workflows = Directory.EnumerateFiles(Repo.Path(".github/workflows"), "*.yml")
            .SelectMany(File.ReadLines);

        Assert.False(File.Exists(Repo.Path(".github/workflows/patches.yml")));
        Assert.DoesNotContain(workflows, line => line.Trim() == "suite: patches");
        Assert.DoesNotContain(Runtime, line => line.Contains("CABINET_RUNTIME_PROBES", StringComparison.Ordinal));
        Assert.Contains($"--filter-not-namespace {probes}) ;;", Driver, StringComparison.Ordinal);
        Assert.DoesNotContain($"--filter-namespace {probes}", Driver, StringComparison.Ordinal);
        Assert.All(
            Directory.EnumerateFiles(Repo.Path("tests/Cabinet.Runtime.Tests/Patches"), "*.cs"),
            file => Assert.Contains($"namespace {probes};", File.ReadAllText(file), StringComparison.Ordinal));
    }

    [Fact]
    public void BatchPluginRunsUseValidatedClassesAndKeepCollectionParallelism()
    {
        var scenarios = Driver.Split("scenarios) filter=", StringSplitOptions.None)[1]
            .Split(";;", StringSplitOptions.None)[0];

        Assert.DoesNotContain(Plugins, line => line.Contains("filter_class", StringComparison.Ordinal));
        Assert.Contains(Runtime, line => line.Contains("selection_json:", StringComparison.Ordinal));
        Assert.Contains(Runtime, line => line.Contains("CABINET_RUNTIME_SELECTION=", StringComparison.Ordinal));
        Assert.Contains("parallel=(--parallel collections)", scenarios, StringComparison.Ordinal);
        Assert.Contains("jq -r '.[].scenario'", scenarios, StringComparison.Ordinal);
        Assert.Contains("filter+=(--filter-class \"$class\")", scenarios, StringComparison.Ordinal);
        Assert.DoesNotContain("parallel=(--parallel none)", scenarios, StringComparison.Ordinal);
    }

    [Fact]
    public void PromotionRequiresCandidateChecksButDoesNotWaitForReleaseChecks()
    {
        var merge = Job(Candidate, "merge-candidate");
        var runtime = Job(Candidate, "candidate-runtime");

        Assert.Contains(merge, line => line.Trim() == "needs: [candidate, checks, build, candidate-runtime]");
        Assert.Contains(merge, line => line.Contains("github.event_name == 'workflow_dispatch'", StringComparison.Ordinal));
        Assert.Contains(merge, line => line.Contains("needs.checks.result == 'success'", StringComparison.Ordinal));
        Assert.Contains(merge, line => line.Contains("needs.build.result == 'success'", StringComparison.Ordinal));
        Assert.DoesNotContain(merge, line => line.Contains("needs.runtime.", StringComparison.Ordinal));
        Assert.DoesNotContain(merge, line => line.Contains("needs.release-gate.", StringComparison.Ordinal));
        Assert.Contains(merge, line => line.Contains("needs.candidate-runtime.result == 'success'", StringComparison.Ordinal));
        Assert.DoesNotContain(merge, line => line.Contains("gh pr merge", StringComparison.Ordinal));
        Assert.Contains(merge, line => line.Contains("gh api \"repos/$GH_REPO/pulls/$PR\"", StringComparison.Ordinal));
        Assert.Contains(merge, line => line.Contains(".state == \"open\"", StringComparison.Ordinal));
        Assert.Contains(merge, line => line.Contains(".draft == false", StringComparison.Ordinal));
        Assert.Contains(merge, line => line.Contains(".user.login == \"github-actions[bot]\"", StringComparison.Ordinal));
        Assert.Contains(merge, line => line.Contains(".head.sha == $head", StringComparison.Ordinal));
        Assert.Contains(merge, line => line.Contains(".head.repo.full_name == $repo", StringComparison.Ordinal));
        Assert.Contains(merge, line => line.Contains(".head.ref == \"catalogue-updates\"", StringComparison.Ordinal));
        Assert.Contains(merge, line => line.Contains(".base.ref == \"main\"", StringComparison.Ordinal));
        Assert.Contains(merge, line => line.Contains(".base.sha == $base", StringComparison.Ordinal));
        Assert.Contains(merge, line => line.Contains(".base.repo.full_name == $repo", StringComparison.Ordinal));
        Assert.Contains(merge, line => line.Contains("repos/$GH_REPO/git/commits/$HEAD", StringComparison.Ordinal));
        Assert.Contains(merge, line => line.Contains(".sha == $head", StringComparison.Ordinal));
        Assert.Contains(merge, line => line.Contains("(.parents | length) == 1", StringComparison.Ordinal));
        Assert.Contains(merge, line => line.Contains(".parents[0].sha == $base", StringComparison.Ordinal));
        Assert.Contains(merge, line => line.Contains("repos/$GH_REPO/git/refs/heads/main", StringComparison.Ordinal));
        Assert.Contains(merge, line => line.Contains("-F force=false", StringComparison.Ordinal));
        Assert.DoesNotContain(merge, line => line.Contains("force=true", StringComparison.Ordinal));
        var pullRequestCheck = merge.ToList().FindIndex(line => line.Contains("pull_request=$(gh api", StringComparison.Ordinal));
        var commitCheck = merge.ToList().FindIndex(line => line.Contains("commit=$(gh api", StringComparison.Ordinal));
        var fastForward = merge.ToList().FindIndex(line => line.Contains("--method PATCH", StringComparison.Ordinal));
        var promoted = merge.ToList().FindIndex(line => line.Contains("echo \"promoted=true\"", StringComparison.Ordinal));
        Assert.True(pullRequestCheck >= 0 && pullRequestCheck < commitCheck && commitCheck < fastForward && fastForward < promoted);
        Assert.Contains(merge, line => line.Contains("\"$current\" != \"$BASE\"", StringComparison.Ordinal));
        Assert.Contains(merge, line => line.Contains("GH_TOKEN: ${{ github.token }}", StringComparison.Ordinal));
        Assert.Contains(merge, line => line.Trim() == "contents: write");
        Assert.Contains(merge, line => line.Trim() == "pull-requests: read");
        Assert.DoesNotContain(merge, line => line.Contains("gh workflow run catalogue-candidate.yml", StringComparison.Ordinal));
        Assert.Contains(runtime, line => line.Contains("selection_json: ${{ needs.candidate.outputs.selection_json }}", StringComparison.Ordinal));
        Assert.Contains(runtime, line => line.Contains("checkout_ref: ${{ needs.candidate.outputs.checkout_sha }}", StringComparison.Ordinal));
        Assert.Contains(Runtime, line => line.Contains("for id in \"${ids[@]}\"", StringComparison.Ordinal));
        Assert.Contains(Runtime, line => line.Contains("scenario-approve \\", StringComparison.Ordinal));
        Assert.Contains(runtime, line => line.Trim() == "packages: read");
    }

    [Fact]
    public void BatchCandidatesAreValidatedAgainstTrustedBaseAndExactModifiedPaths()
    {
        var candidate = Job(Candidate, "candidate");

        Assert.DoesNotContain(candidate, line => line.StartsWith("    if:", StringComparison.Ordinal));
        Assert.Contains(candidate, line => line.Contains("ref: ${{ github.sha }}", StringComparison.Ordinal));
        Assert.Contains(candidate, line => line.Contains("persist-credentials: false", StringComparison.Ordinal));
        Assert.Contains(candidate, line => line.Contains("echo \"checkout_sha=$HEAD\"", StringComparison.Ordinal));
        Assert.Contains(candidate, line => line.Contains("GH_TOKEN: ${{ github.token }}", StringComparison.Ordinal));
        Assert.Contains(candidate, line => line.Contains("[[ \"$EVENT_NAME\" == workflow_dispatch && \"$REF\" == refs/heads/main", StringComparison.Ordinal));
        Assert.Contains(candidate, line => line.Contains("[[ \"$PR\" =~ ^[1-9][0-9]*$ && \"$HEAD\" =~ ^[0-9a-f]{40}$ ]]", StringComparison.Ordinal));
        Assert.Contains(candidate, line => line.Contains("repos/$REPOSITORY/git/ref/heads/main", StringComparison.Ordinal));
        Assert.Contains(candidate, line => line.Contains(".user.login == \"github-actions[bot]\"", StringComparison.Ordinal));
        Assert.Contains(candidate, line => line.Contains(".head.sha == $head", StringComparison.Ordinal));
        Assert.Contains(candidate, line => line.Contains(".base.sha == $base", StringComparison.Ordinal));
        Assert.Contains(candidate, line => line.Contains("git fetch --no-tags origin \"$HEAD\"", StringComparison.Ordinal));
        Assert.Contains(candidate, line => line.Contains("git rev-list --parents -n1 \"$HEAD\"", StringComparison.Ordinal));
        var ancestry = candidate.ToList().FindIndex(line => line.Contains("git rev-list --parents -n1", StringComparison.Ordinal));
        var diff = candidate.ToList().FindIndex(line => line.Contains("git diff --raw --no-renames", StringComparison.Ordinal));
        Assert.True(ancestry >= 0 && ancestry < diff);
        Assert.Contains(candidate, line => line.Contains("[ \"${#parents[@]}\" -eq 2 ]", StringComparison.Ordinal));
        Assert.Contains(candidate, line => line.Contains("\"${parents[0]}\" = \"$HEAD\"", StringComparison.Ordinal));
        Assert.Contains(candidate, line => line.Contains("\"${parents[1]}\" = \"$BASE\"", StringComparison.Ordinal));
        Assert.Contains(candidate, line => line.Contains("git diff --raw --no-renames", StringComparison.Ordinal));
        Assert.Contains(candidate, line => line.Contains("[ \"${#changed[@]}\" -ge 2 ]", StringComparison.Ordinal));
        Assert.Contains(candidate, line => line.Contains("declare -A seen_ids=()", StringComparison.Ordinal));
        Assert.Contains(candidate, line => line.Contains("entry_paths+=(\"$path\")", StringComparison.Ordinal));
        Assert.Contains(candidate, line => line.Contains("100644\\ 100644", StringComparison.Ordinal));
        Assert.Contains(candidate, line => line.Contains("flatpak/io.github.mark12870.cabinet.metainfo.xml", StringComparison.Ordinal));
        Assert.Contains(candidate, line => line.Contains("catalogue-updates validate", StringComparison.Ordinal));
        Assert.Contains(candidate, line => line.Contains("\"$baseline\" \"${RUNNER_TEMP}/catalogue-ids.json\"", StringComparison.Ordinal));
        Assert.Contains(candidate, line => line.Contains("[.[].path] | sort) == ($paths | sort)", StringComparison.Ordinal));
        Assert.Contains(candidate, line => line.Contains("head.ref == \"catalogue-updates\"", StringComparison.Ordinal));
    }

    [Fact]
    public void CatalogueUpdateProposalsBatchOnOneSignedBranchAndDispatchTrustedCi()
    {
        var workflow = Repo.Lines(".github/workflows/catalogue-updates.yml");
        var propose = Job(workflow, "propose");

        Assert.DoesNotContain(propose, line => line.Trim() == "matrix:");
        Assert.DoesNotContain(propose, line => line.Trim() == "strategy:");
        Assert.Contains(propose, line => line.Contains("ref: ${{ needs.discover.outputs.base }}", StringComparison.Ordinal));
        Assert.Contains(propose, line => line.Contains("dotnet build tools/Cabinet.Ci", StringComparison.Ordinal));
        Assert.Contains(propose, line => line.Contains("catalogue-updates release", StringComparison.Ordinal));
        Assert.Contains(propose, line => line.Contains("date -u +%F", StringComparison.Ordinal));
        Assert.Contains(propose, line => line.Contains("id: pr", StringComparison.Ordinal));
        Assert.Contains(propose, line => line.Contains("token: ${{ github.token }}", StringComparison.Ordinal));
        Assert.Contains(propose, line => line.Contains("sign-commits: true", StringComparison.Ordinal));
        Assert.Contains(propose, line => line.Trim() == "add-paths: |");
        Assert.Contains(propose, line => line.Trim() == "data/library/**/*.yml");
        Assert.Contains(propose, line => line.Trim() == "flatpak/io.github.mark12870.cabinet.metainfo.xml");
        Assert.Contains(propose, line => line.Contains("Batch catalogue updates [skip ci]", StringComparison.Ordinal));
        Assert.Contains(propose, line => line.Trim() == "title: 'Batch catalogue updates'");
        Assert.Equal(1, propose.Count(line => line.Contains("[skip ci]", StringComparison.Ordinal)));
        Assert.Contains(propose, line => line.Contains("branch: catalogue-updates", StringComparison.Ordinal));
        Assert.Contains(propose, line => line.Contains("catalogue-ids.json", StringComparison.Ordinal));
        Assert.Contains(propose, line => line.Contains("steps.pr.outputs.pull-request-head-sha", StringComparison.Ordinal));
        Assert.Contains(propose, line => line.Contains("gh workflow run catalogue-candidate.yml --ref main -f candidate_pr=\"$PR\" -f candidate_head=\"$HEAD\"", StringComparison.Ordinal));
        Assert.Contains(propose, line => line.Contains(".state == \"open\" and .head.sha == $head", StringComparison.Ordinal));
        Assert.Contains(propose, line => line.Contains("main moved after discovery", StringComparison.Ordinal));
        Assert.Equal(1, propose.Count(line => line.Contains("gh workflow run catalogue-candidate.yml", StringComparison.Ordinal)));
        Assert.Contains(propose, line => line.Trim() == "actions: write");
        Assert.Contains(propose, line => line.Trim() == "contents: write");
        Assert.Contains(propose, line => line.Trim() == "pull-requests: write");
    }

    [Fact]
    public void APrefixChangeRunsItsVendorsScenariosBeforeAReleasePublishes()
    {
        var scope = Job(Ci, "scope");
        var scenarios = Job(Ci, "prefix-scenarios");
        var publish = Job(Ci, "publish");

        Assert.Contains(scope, line => line.Contains("-- 'data/library/*/prefix-*.yml'", StringComparison.Ordinal));
        Assert.Contains(scenarios, line => line.Contains("include: ${{ fromJSON(needs.scope.outputs.prefix-shards) }}", StringComparison.Ordinal));
        Assert.Contains(scenarios, line => line.Trim() == "suite: scenarios");
        Assert.Contains(scope, line => line.Contains("Cabinet.Ci.dll\" scenario-machine", StringComparison.Ordinal));
        Assert.Contains(scenarios, line => line.Trim() == "machine: ${{ matrix.machine }}");
        Assert.Contains(publish, line => line.Contains("needs: [checks, build, runtime, prefix-scenarios, release-gate]", StringComparison.Ordinal));
        Assert.Contains(publish, line => line.Contains("needs.prefix-scenarios.result == 'success' || needs.prefix-scenarios.result == 'skipped'", StringComparison.Ordinal));
    }

    [Fact]
    public void ARefusedEntryIsLeftOutOfTheNextBatchRatherThanHoldingBackTheRest()
    {
        var retry = Job(Candidate, "propose-approved");
        var discover = Job(Repo.Lines(".github/workflows/catalogue-updates.yml"), "discover");

        Assert.Contains(retry, line => line.Contains("needs.candidate-runtime.result == 'failure'", StringComparison.Ordinal));
        Assert.Contains(retry, line => line.Contains("inputs.excluded == ''", StringComparison.Ordinal));
        Assert.Contains(retry, line => line.Contains("scenario-approve runtime/TestResults/runtime.trx \"$id\"", StringComparison.Ordinal));
        Assert.Contains(retry, line => line.Contains("gh workflow run catalogue-updates.yml --ref main -f exclude=\"${refused[*]}\"", StringComparison.Ordinal));
        Assert.DoesNotContain(retry, line => line.Contains("contents: write", StringComparison.Ordinal));
        Assert.Contains(discover, line => line.Contains("EXCLUDE: ${{ inputs.exclude }}", StringComparison.Ordinal));
        Assert.Contains(Repo.Lines(".github/workflows/catalogue-updates.yml"), line => line.Trim() == "-f excluded=\"$EXCLUDED\"");
        Assert.Contains(discover, line => line.Contains("[[ \"$EXCLUDE\" =~ ^([a-z0-9]+(-[a-z0-9]+)*( |$))*$ ]]", StringComparison.Ordinal));
    }

    [Fact]
    public void DiscoveryReportsRunWithoutWriterCredentialsAndSurviveSourceFailures()
    {
        var workflow = Repo.Lines(".github/workflows/catalogue-updates.yml");
        var discover = Job(workflow, "discover");
        var propose = Job(workflow, "propose");

        Assert.Contains(discover, line => line.Trim() == "if: always()");
        Assert.Contains(discover, line => line.Contains("exit \"$status\"", StringComparison.Ordinal));
        Assert.Contains(discover, line => line.Contains("base: ${{ steps.discover.outputs.base }}", StringComparison.Ordinal));
        Assert.Contains(propose, line => line.Trim() == "!cancelled()");
    }

    [Fact]
    public void BatchCandidatesTestAndPublishOneValidatedBuildOnlyAfterPromotion()
    {
        var checks = Job(Candidate, "checks");
        var build = Job(Candidate, "build");
        var candidateGeneralRuntime = Job(Candidate, "runtime");
        var runtime = Job(Candidate, "candidate-runtime");
        var normalRuntime = Job(Ci, "runtime");
        var publish = Job(Candidate, "publish");

        Assert.Contains(checks, line => line.Contains("checkout_ref: ${{ needs.candidate.outputs.checkout_sha }}", StringComparison.Ordinal));
        Assert.Contains(build, line => line.Contains("checkout_ref: ${{ needs.candidate.outputs.checkout_sha }}", StringComparison.Ordinal));
        Assert.Contains(candidateGeneralRuntime, line => line.Contains("checkout_ref: ${{ needs.candidate.outputs.checkout_sha }}", StringComparison.Ordinal));
        Assert.DoesNotContain(candidateGeneralRuntime, line => line.TrimStart().StartsWith("suite:", StringComparison.Ordinal));
        Assert.Contains(runtime, line => line.Contains("selection_json: ${{ needs.candidate.outputs.selection_json }}", StringComparison.Ordinal));
        Assert.Contains(runtime, line => line.Contains("checkout_ref: ${{ needs.candidate.outputs.checkout_sha }}", StringComparison.Ordinal));
        Assert.Contains(normalRuntime, line => line.Contains("checkout_ref: ${{ github.sha }}", StringComparison.Ordinal));
        Assert.DoesNotContain(Ci, line => line.Contains("candidate_pr", StringComparison.Ordinal) || line.Contains("candidate_head", StringComparison.Ordinal));
        Assert.Contains(publish, line => line.Contains("needs.checks.result == 'success'", StringComparison.Ordinal));
        Assert.Contains(publish, line => line.Contains("needs.runtime.result == 'success'", StringComparison.Ordinal));
        Assert.Contains(publish, line => line.Contains("needs.merge-candidate.outputs.promoted == 'true'", StringComparison.Ordinal));
        Assert.Contains(publish, line => line.Contains("needs.candidate-runtime.result == 'success'", StringComparison.Ordinal));
        Assert.Contains(publish, line => line.Contains("needs.release-gate.outputs.release == 'true'", StringComparison.Ordinal));
        Assert.Contains(publish, line => line.Contains("source_sha: ${{ needs.candidate.outputs.checkout_sha }}", StringComparison.Ordinal));
        Assert.Contains(publish, line => line.Contains("release: true", StringComparison.Ordinal));
        Assert.Contains(Publish, line => line.Contains("group: cabinet-publish", StringComparison.Ordinal));
        Assert.Contains(Publish, line => line.Contains("ref: ${{ inputs.source_sha }}", StringComparison.Ordinal));
        Assert.Contains(Publish, line => line.Contains("Confirm main still points at the source", StringComparison.Ordinal));
        Assert.DoesNotContain(Ci, line => line.Contains("gh workflow run catalogue-candidate.yml", StringComparison.Ordinal));
    }

    [Fact]
    public void OrdinaryAndCandidateWorkflowsShareChecksAndPublishingWithoutCandidateInputsInCi()
    {
        Assert.Contains(Ci, line => line.Contains("uses: ./.github/workflows/checks.yml", StringComparison.Ordinal));
        Assert.Contains(Candidate, line => line.Contains("uses: ./.github/workflows/checks.yml", StringComparison.Ordinal));
        Assert.Contains(Ci, line => line.Contains("uses: ./.github/workflows/publish.yml", StringComparison.Ordinal));
        Assert.Contains(Candidate, line => line.Contains("uses: ./.github/workflows/publish.yml", StringComparison.Ordinal));
        Assert.Contains(Checks, line => line.Contains("run: scripts/checks.sh", StringComparison.Ordinal));
        Assert.DoesNotContain(Checks, line => line.Contains("candidate", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(Ci, line => line.Contains("candidate", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(Publish, line => line.Trim() == "pages: write");
        Assert.Contains(Publish, line => line.Trim() == "id-token: write");
        Assert.DoesNotContain(Publish, line => line.Contains("secrets.PAT", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(Publish, line => line.Contains("actions/download-artifact@v8", StringComparison.Ordinal));
        Assert.All(new[] { Job(Ci, "release-gate"), Job(Candidate, "release-gate") }, gate =>
        {
            Assert.Contains(gate, line => line.Trim() == "container:");
            Assert.Contains(gate, line => line.Trim() == "image: ghcr.io/flathub-infra/flatpak-github-actions:gnome-50");
        });
    }

    [Fact]
    public void CatalogueCandidateDispatchIsSeparateAndScheduledBeforeTheFullPluginSuite()
    {
        var updates = Repo.Lines(".github/workflows/catalogue-updates.yml");

        Assert.Contains(Candidate, line => line.Trim() == "workflow_dispatch:");
        Assert.DoesNotContain(Candidate, line => line.Trim() is "push:" or "pull_request:");
        Assert.Contains(updates, line => line.Trim() == "- cron: '23 23 * * *'");
        Assert.Contains(Plugins, line => line.Trim() == "- cron: '23 0 * * *'");
    }

    [Theory]
    [InlineData("EMAIL_IMAP_HOST", "vars.EMAIL_IMAP_HOST")]
    [InlineData("EMAIL_IMAP_PASSWORD", "secrets.EMAIL_IMAP_PASSWORD")]
    public void TheRuntimeMailboxSettingsReachTheScenarioCredentialsFile(string name, string source)
    {
        Assert.Contains(Runtime, line => line.Trim() == $"{name}:");
        Assert.Contains(Runtime, line => line.Contains($"{name}: ${{{{ secrets.{name} }}}}", StringComparison.Ordinal));
        Assert.Contains(Runtime, line => line.Contains($"--env {name}", StringComparison.Ordinal));
        Assert.Contains(Plugins, line => line.Contains($"{name}: ${{{{ {source} }}}}", StringComparison.Ordinal));
        Assert.Contains($"{name}=%s", Driver, StringComparison.Ordinal);
    }

    [Fact]
    public void NoFixtureAVendorOwnsRidesInThePublishedImage()
    {
        var shipped = Catalogue.Entries().ToDictionary(entry => entry.Id);

        var exposed = Repo.Lines("scripts/setup-runtime-tests.sh")
            .Select(line => line.Trim())
            .Where(line => line.StartsWith("install_entry ", StringComparison.Ordinal))
            .Select(line => shipped[line.Split(' ')[1]])
            .Where(entry => !Redistributable.Contains(entry.Licence))
            .Select(entry => entry.Kind == PluginKind.Windows
                ? $"prefixes/{entry.Prefix}"
                : $"native/{entry.Id}")
            .Where(fixture => !Driver.Contains(fixture, StringComparison.Ordinal));

        Assert.Empty(exposed);
    }

    [Fact]
    public void APrivateNativeFixtureIsCachedAndStrippedWithTheBundlesItPublished()
    {
        Assert.Equal(2, Driver.Split("=$(private_fixtures) || die").Length - 1);
        Assert.Contains("declare -f private_paths private_fixtures", Driver, StringComparison.Ordinal);
        Assert.Contains("tar --list --file \"$archive\"", Driver, StringComparison.Ordinal);
        Assert.Contains("[[ $path == */native/* && -d $ROOT/$path ]] || continue", Driver, StringComparison.Ordinal);
    }

    [Fact]
    public void OnlyThePublishTouchesThePublishedHistory()
    {
        var build = Repo.Read(".github/workflows/build.yml");
        var publish = Publish.Select(line => line.Trim()).ToList();

        Assert.DoesNotContain("seed-repo.sh", build, StringComparison.Ordinal);
        Assert.Contains("cp -al _site/repo published-repo", publish);
        Assert.True(publish.FindIndex(line => line.Contains("seed-repo.sh", StringComparison.Ordinal))
                    < publish.FindIndex(line => line.Contains("build-commit-from", StringComparison.Ordinal)));
        Assert.Contains("restore-keys: published-repo-", publish);
        Assert.Contains("scripts/seed-repo.sh \"$(scripts/pages-url.sh)\" _site/repo published-repo", publish);
        Assert.Contains("flatpak build-commit-from --no-update-summary \\", publish);
        Assert.Equal(2, publish.Count(line => line == "path: published-repo"));
    }

    [Fact]
    public void ThePublishedRepoKeepsOnlyTheNewestDebugSymbolsToStayUnderThePagesLimit()
    {
        var publish = Publish.Select(line => line.Trim()).ToList();
        var debugPruned = publish.IndexOf("ostree --repo=_site/repo prune --refs-only --depth=0 --only-branch=\"${debug}\"");

        Assert.Equal("debug=\"runtime/${APP_ID}.Debug/x86_64/stable\"", publish[debugPruned - 2]);
        Assert.True(debugPruned < publish.FindIndex(line => line.Contains("flatpak build-update-repo", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(".github/workflows/ci.yml")]
    [InlineData(".github/workflows/catalogue-candidate.yml")]
    public void EveryCallerGrantsWhatThePublishAsksFor(string caller)
    {
        var requested = Permissions(Job(Publish, "publish"));
        var granted = Permissions(Job(Repo.Lines(caller), "publish"));

        Assert.Empty(requested.Except(granted));
    }

    private static IEnumerable<string> Permissions(IReadOnlyList<string> job) => job
        .SkipWhile(line => line.Trim() != "permissions:")
        .Skip(1)
        .TakeWhile(line => line.StartsWith("      ", StringComparison.Ordinal))
        .Select(line => line.Trim());

    [Theory]
    [InlineData(".github/workflows/runtime.yml", "runtime", "actions/download-artifact@v8", "download")]
    [InlineData(".github/workflows/publish.yml", "publish", "actions/deploy-pages@v5", "deploy")]
    public void AnArtifactJustUploadedIsAskedForAgainOnceTheListingCatchesUp(string workflow, string job, string action, string id)
    {
        var steps = Job(Repo.Lines(workflow), job).Select(line => line.Trim()).ToList();
        var first = steps.IndexOf($"id: {id}");

        Assert.Equal(2, steps.Count(line => line == $"- uses: {action}"));
        Assert.Equal("continue-on-error: true", steps[first + 1]);
        Assert.Equal(2, steps.Count(line => line == $"if: steps.{id}.outcome == 'failure'"));
        Assert.Contains("run: sleep 30", steps);
    }

    [Fact]
    public void TheRedeployAsksForTheSameArtifactAsTheDeploy()
    {
        var steps = Job(Repo.Lines(".github/workflows/publish.yml"), "publish").Select(line => line.Trim());

        Assert.Equal(2, steps.Count(line => line == "artifact_name: github-pages-${{ github.run_attempt }}"));
    }

    [Fact]
    public void NothingIsDeletedToMakeRoomOnARunnerWithSpaceToSpare()
    {
        Assert.DoesNotContain(Runtime.Concat(Fixtures), line => line.Contains("rm -rf /usr/local/lib/android", StringComparison.Ordinal));
    }

    [Fact]
    public void ThePluginsRunReportsEveryShardOnceAfterTheyEnd()
    {
        var vendors = Job(Plugins, "vendors").Select(line => line.Trim()).ToList();
        var runtime = Runtime.Select(line => line.Trim()).ToList();

        Assert.Contains(vendors, line => line.Contains("scenario-report $(find runtime -path '*/TestResults/runtime.trx' | sort)", StringComparison.Ordinal));
        Assert.Contains("if: always() && inputs.suite == 'scenarios' && inputs.selection_json != ''", runtime);
        Assert.DoesNotContain(runtime, line => line.Contains("df -h / | tee", StringComparison.Ordinal));
    }

    [Fact]
    public void AnOutdatedPublishIsSkippedRatherThanFailed()
    {
        var current = Job(Publish, "current");
        var publish = Job(Publish, "publish");

        Assert.DoesNotContain(current, line => line.Contains("exit 1", StringComparison.Ordinal));
        Assert.Contains(publish, line => line.Trim() == "needs: current");
        Assert.Contains(publish, line => line.Trim() == "if: needs.current.outputs.current == 'true'");
    }

    [Fact]
    public void ASeedThatBacksOffSaysSoOnTheRun()
    {
        Assert.Contains("echo \"::warning::the pull from ${url} failed; retrying in $((attempt * 60)) s\"",
            Repo.Lines("scripts/seed-repo.sh").Select(line => line.Trim()));
    }

    [Fact]
    public void OnlyAToolboxCanLoseItsDocumentPortal()
    {
        var check = Assert.Single(
            Repo.Lines("scripts/setup-runtime-tests.sh"),
            line => line.Contains("\"$documents/by-app\"", StringComparison.Ordinal));

        Assert.StartsWith("if [ \"$CABINET_RUNTIME_BACKEND\" = toolbox ] && ", check, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("scripts/setup-runtime-tests.sh")]
    [InlineData("scripts/runtime-ci.sh")]
    public void OneListOfPackagesServesBothTheToolboxAndTheImage(string script)
    {
        Assert.Contains(Repo.Lines(script), line => line.Contains("runtime-packages.txt"));
    }

    [Fact]
    public void ThePackagesAreInstalledOnAPulledImageToo()
    {
        var steps = string.Join('\n', Job(Runtime, "runtime"))
            .Split("\n      - ", StringSplitOptions.None);

        var prepare = Assert.Single(steps, step => step.Contains("runtime-ci.sh prepare", StringComparison.Ordinal));
        Assert.DoesNotContain(prepare.Split('\n'), line => Names(line, "if"));
    }

    private static bool Names(string line, string key) =>
        line.TrimStart().StartsWith(key + ":", StringComparison.Ordinal);

    private static IReadOnlyList<string> Job(string[] workflow, string name)
    {
        var body = workflow
            .SkipWhile(line => line != $"  {name}:")
            .Skip(1)
            .TakeWhile(line => line.Length == 0 || line.StartsWith("   ", StringComparison.Ordinal))
            .ToList();

        Assert.NotEmpty(body);
        return body;
    }
}
