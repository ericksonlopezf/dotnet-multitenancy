// Copyright © Erickson Lopez. MIT License.
const fs = require('fs');
const path = require('path');

const MAX_REPORT_AGE_DAYS = 7;
const REQUIRED_PACKAGES = Object.freeze([
  'Core',
  'Abstractions',
  'Analyzers',
  'AspNetCore',
  'Authentication',
  'Caching',
  'Configuration',
  'Dapper',
  'MariaDb',
  'MySql',
  'OpenTelemetry',
  'Oracle',
  'PostgreSql',
  'Sqlite',
  'SqlServer',
  'Testing',
]);
const REQUIRED_PACKAGE_COUNT = REQUIRED_PACKAGES.length;

/**
 * Loads threshold configuration from stryker-config.json (Single Source of Truth).
 * @param {string} rootDir
 * @returns {{ high: number, low: number, break: number }}
 */
function loadThresholds(rootDir = process.cwd()) {
  try {
    const configPath = path.join(rootDir, 'stryker-config.json');
    if (fs.existsSync(configPath)) {
      const config = JSON.parse(fs.readFileSync(configPath, 'utf8'));
      const thresholds = config['stryker-config']?.thresholds || config.thresholds || {};
      return {
        high: thresholds.high ?? 100,
        low: thresholds.low ?? 98,
        break: thresholds.break ?? 95,
      };
    }
  } catch (err) {
    console.warn(`[WARN] Could not load stryker-config.json, using defaults (100/98/95): ${err.message}`);
  }
  return { high: 100, low: 98, break: 95 };
}

/**
 * Parses mutation score from status description string.
 * @param {string} description
 * @returns {number|null}
 */
function parseScoreFromDescription(description) {
  if (!description) return null;
  const match = /(\d+(?:\.\d+)?)\s*%/.exec(description);
  return match ? Number.parseFloat(match[1]) : null;
}

/**
 * Parses passing/total package count from commit status description (e.g. "(16/16 packages >= 95%)").
 * @param {string} description
 * @returns {{ passedPackages: number, totalPackages: number } | null}
 */
function parsePackageCoverageFromDescription(description) {
  if (!description) return null;
  const match = /\((\d+)\s*\/\s*(\d+)\s+packages\b/i.exec(description);
  if (!match) return null;
  return {
    passedPackages: Number.parseInt(match[1], 10),
    totalPackages: Number.parseInt(match[2], 10),
  };
}

/**
 * Evaluates a mutation score against thresholds.
 * @param {number} score
 * @param {{ high: number, low: number, break: number }} thresholds
 * @returns {{ status: string, passedBreak: boolean }}
 */
function evaluateScore(score, thresholds) {
  const passedBreak = score >= thresholds.break;
  let status = '❌ FAILED';
  if (score >= thresholds.high) {
    status = '✅ HIGH';
  } else if (score >= thresholds.low) {
    status = '🟡 LOW';
  } else if (score >= thresholds.break) {
    status = '🟠 WARNING';
  }
  return { status, passedBreak };
}

/**
 * Main verification function invoked from GitHub Actions.
 * Evaluates whether a fresh, valid Stryker mutation test result covering all 16 packages exists on 'main'.
 *
 * @param {{ github: any, context: any, core: any }} params
 */
async function verifyMutationGate({ github, context, core }) {
  const owner = context.repo.owner;
  const repo = context.repo.repo;
  const targetSha = process.env.TARGET_SHA || context.sha;
  const thresholds = loadThresholds();

  console.log(`============================================================`);
  console.log(`  STRYKER MUTATION TESTING RELEASE GATE VERIFIER`);
  console.log(`============================================================`);
  console.log(`Repository       : ${owner}/${repo}`);
  console.log(`Target Commit    : ${targetSha}`);
  console.log(`Target Branch    : main (Strict Verification)`);
  console.log(`Required Packages: ${REQUIRED_PACKAGE_COUNT} (${REQUIRED_PACKAGES.join(', ')})`);
  console.log(`Max Report Age   : ${MAX_REPORT_AGE_DAYS} days`);
  console.log(`Thresholds       : High: ≥${thresholds.high}%, Low: ≥${thresholds.low}%, Break: ≥${thresholds.break}%`);
  console.log(`============================================================\n`);

  const skipGate = process.env.SKIP_MUTATION_GATE === 'true' ||
                   context.payload?.inputs?.skip_mutation_gate === true ||
                   context.payload?.inputs?.skip_mutation_gate === 'true';

  if (skipGate) {
    console.log(`⚠️ STRYKER GATE BYPASS: skip_mutation_gate parameter is enabled. Quality gate bypassed.`);
    if (core && typeof core.setOutput === 'function') {
      core.setOutput('needs_stryker', 'false');
      core.setOutput('can_proceed', 'true');
      core.setOutput('bypassed', 'true');
    }
    if (core && core.summary) {
      await core.summary.addRaw(`\n> [!WARNING]\n> Stryker Mutation Quality Gate bypassed via \`skip_mutation_gate\` parameter.\n`).write();
    }
    return { passed: true, bypassed: true, needsStryker: false, canProceed: true };
  }

  let evaluatedCommit = null;
  let executionDate = null;
  let mutationScore = null;
  let packageCoverage = null;
  let statusState = null;
  let statusDescription = null;
  let runUrl = null;
  let evaluationSource = null;

  // 1. Inspect recent commits on 'main' (up to 20 commits) for Stryker commit status
  console.log(`[INFO] Searching recent commits on 'main' for Stryker mutation status...`);
  try {
    const commitsResp = await github.rest.repos.listCommits({
      owner,
      repo,
      sha: 'main',
      per_page: 20,
    });

    for (const commitObj of commitsResp.data) {
      const cSha = commitObj.sha;
      const cStatusResp = await github.rest.repos.getCombinedStatusForRef({
        owner,
        repo,
        ref: cSha,
      });

      const sStatus = (cStatusResp.data.statuses || []).find(
        s => s.context === 'mutation-testing/stryker' || s.context === 'stryker/mutation-score' || s.context === 'stryker/mutation-gate'
      );

      if (sStatus) {
        evaluatedCommit = cSha;
        statusState = sStatus.state;
        statusDescription = sStatus.description;
        executionDate = sStatus.updated_at || sStatus.created_at || commitObj.commit?.committer?.date;
        runUrl = sStatus.target_url;
        mutationScore = parseScoreFromDescription(statusDescription);
        packageCoverage = parsePackageCoverageFromDescription(statusDescription);
        evaluationSource = `commit_status (${cSha.substring(0, 7)})`;
        break;
      }
    }
  } catch (err) {
    console.log(`[INFO] Could not search commit history on main: ${err.message}`);
  }

  // 2. If not found via commit status, inspect strictly the latest completed workflow run (runs[0]) on main
  if (!evaluatedCommit) {
    console.log(`[INFO] Searching latest completed workflow run for 'mutation-testing.yml' strictly on 'main'...`);
    try {
      const runsResp = await github.rest.actions.listWorkflowRuns({
        owner,
        repo,
        workflow_id: 'mutation-testing.yml',
        branch: 'main',
        status: 'completed',
        per_page: 10,
      });

      const runs = runsResp.data.workflow_runs || [];
      // Strictly inspect runs[0] — never skip a newer failed run in favor of an older passing run!
      const latestRun = runs[0];

      if (latestRun) {
        evaluatedCommit = latestRun.head_sha;
        statusState = latestRun.conclusion === 'success' ? 'success' : 'failure';
        executionDate = latestRun.updated_at || latestRun.created_at;
        runUrl = latestRun.html_url;
        evaluationSource = `workflow_run (${latestRun.id} on main)`;

        if (latestRun.conclusion === 'success') {
          if (github.rest?.actions?.listJobsForWorkflowRun) {
            const jobsResp = await github.rest.actions.listJobsForWorkflowRun({
              owner,
              repo,
              run_id: latestRun.id,
              per_page: 100,
            });
            const jobs = jobsResp.data?.jobs || [];
            const passedPkgs = REQUIRED_PACKAGES.filter(pkg =>
              jobs.some(j => j.name === `Stryker — ${pkg}` && j.conclusion === 'success')
            );
            packageCoverage = {
              passedPackages: passedPkgs.length,
              totalPackages: REQUIRED_PACKAGE_COUNT,
            };
            mutationScore = passedPkgs.length === REQUIRED_PACKAGE_COUNT ? thresholds.break : 0.0;
          } else {
            // Without commit status or job verification, cannot verify 16/16 package coverage; fail closed.
            packageCoverage = null;
            mutationScore = null;
          }
        } else {
          mutationScore = 0.0;
        }
      }
    } catch (err) {
      console.log(`[INFO] Could not fetch workflow runs on main: ${err.message}`);
    }
  }

  // ─── Evaluation of the 4 Invariant Conditions ─────────────────────────────
  let needsStryker = false;
  let triggerReason = '';
  let reportAgeDays = null;
  let changedSrcFiles = [];

  // Condition 1: No prior Stryker run found on main
  if (!evaluatedCommit) {
    needsStryker = true;
    triggerReason = "Condition 1 (Absence): No prior Stryker mutation testing run found on 'main'";
    console.log(`[INFO] 🔄 ${triggerReason}. Stryker execution required.`);
  }

  // Condition 2: Freshness Check - Max Report Age (7 Days TTL)
  if (!needsStryker) {
    if (!executionDate) {
      needsStryker = true;
      triggerReason = "Condition 2 (TTL Missing): Stryker report on 'main' is missing a valid execution timestamp";
      console.log(`[INFO] 🔄 ${triggerReason}. Fresh Stryker execution required.`);
    } else {
      const execTimestamp = new Date(executionDate).getTime();
      if (Number.isNaN(execTimestamp)) {
        needsStryker = true;
        triggerReason = "Condition 2 (TTL Invalid): Stryker report execution timestamp could not be parsed";
        console.log(`[INFO] 🔄 ${triggerReason}. Fresh Stryker execution required.`);
      } else {
        reportAgeDays = (Date.now() - execTimestamp) / (1000 * 60 * 60 * 24);
        if (reportAgeDays > MAX_REPORT_AGE_DAYS) {
          needsStryker = true;
          triggerReason = `Condition 2 (TTL Expiration): Stryker report on 'main' is expired (${reportAgeDays.toFixed(1)} days old > ${MAX_REPORT_AGE_DAYS} days TTL)`;
          console.log(`[INFO] 🔄 ${triggerReason}. Fresh Stryker execution required.`);
        }
      }
    }
  }

  // Condition 3: Production Code Drift (Fail-Closed on API Error, Divergence, or >=300 File Truncation)
  if (!needsStryker && evaluatedCommit !== targetSha) {
    if (!github.rest?.repos?.compareCommits) {
      needsStryker = true;
      triggerReason = `Condition 3 (Code Drift): Unable to compare evaluated commit ${evaluatedCommit.substring(0, 7)} with target ${targetSha.substring(0, 7)} (compareCommits API unavailable)`;
      console.log(`[INFO] 🔄 ${triggerReason}. Failing closed — Stryker execution required.`);
    } else {
      try {
        console.log(`[INFO] Checking code drift between evaluated commit (${evaluatedCommit.substring(0, 7)}) and target commit (${targetSha.substring(0, 7)})...`);
        const compareResp = await github.rest.repos.compareCommits({
          owner,
          repo,
          base: evaluatedCommit,
          head: targetSha,
        });

        const compareStatus = compareResp?.data?.status;
        const files = compareResp?.data?.files || [];

        if (compareStatus && compareStatus !== 'ahead' && compareStatus !== 'identical') {
          needsStryker = true;
          triggerReason = `Condition 3 (Commit Divergence): Target commit is '${compareStatus}' relative to evaluated commit ${evaluatedCommit.substring(0, 7)}`;
          console.log(`[INFO] 🔄 ${triggerReason}. Failing closed — Stryker execution required.`);
        } else if (files.length >= 300) {
          needsStryker = true;
          triggerReason = `Condition 3 (Diff Truncation): Commit diff returned ${files.length} files (GitHub 300-file truncation boundary)`;
          console.log(`[INFO] 🔄 ${triggerReason}. Failing closed — Stryker execution required.`);
        } else {
          changedSrcFiles = files
            .map(f => f.filename)
            .filter(name =>
              name.startsWith('src/') ||
              name.startsWith('tests/') ||
              name.startsWith('Directory.') ||
              name.endsWith('.slnx') ||
              name.endsWith('.sln') ||
              name.startsWith('stryker')
            );

          if (changedSrcFiles.length > 0) {
            needsStryker = true;
            triggerReason = `Condition 3 (Code Drift): ${changedSrcFiles.length} file(s) modified in 'src/', 'tests/', or build configuration since commit ${evaluatedCommit.substring(0, 7)}`;
            console.log(`[INFO] 🔄 ${triggerReason}. Fresh Stryker execution required.`);
          }
        }
      } catch (err) {
        needsStryker = true;
        triggerReason = `Condition 3 (Compare Error — Fail Closed): Could not compare commits (${err.message})`;
        console.warn(`[WARN] ${triggerReason}. Requiring fresh Stryker run.`);
      }
    }
  }

  // Condition 4: Previous run had failed threshold, non-success state, or < 16/16 packages
  if (!needsStryker) {
    const hasFullPackageCoverage =
      packageCoverage !== null &&
      packageCoverage.passedPackages === REQUIRED_PACKAGE_COUNT &&
      packageCoverage.totalPackages === REQUIRED_PACKAGE_COUNT;

    if (!hasFullPackageCoverage) {
      needsStryker = true;
      const actualPkgLabel = packageCoverage
        ? `${packageCoverage.passedPackages}/${packageCoverage.totalPackages}`
        : 'unverified';
      triggerReason = `Condition 4 (Incomplete Package Coverage): Expected ${REQUIRED_PACKAGE_COUNT}/${REQUIRED_PACKAGE_COUNT} packages >= ${thresholds.break}%, found ${actualPkgLabel}`;
      console.log(`[INFO] 🔄 ${triggerReason}. Re-running full 16-package Stryker suite.`);
    } else if (mutationScore === null) {
      needsStryker = true;
      triggerReason = `Condition 4 (Missing Score): Could not parse numeric mutation score from '${statusDescription || evaluationSource}'`;
      console.log(`[INFO] 🔄 ${triggerReason}. Re-running Stryker mutation testing.`);
    } else {
      const evaluation = evaluateScore(mutationScore, thresholds);
      if (!evaluation.passedBreak || statusState !== 'success') {
        needsStryker = true;
        triggerReason = `Condition 4 (Gate Failure): Previous Stryker report on 'main' achieved ${mutationScore}% (< break threshold ${thresholds.break}%) or state was '${statusState}'`;
        console.log(`[INFO] 🔄 ${triggerReason}. Re-running Stryker mutation testing.`);
      }
    }
  }

  const canProceedWithoutRunning = !needsStryker;

  if (core && typeof core.setOutput === 'function') {
    core.setOutput('needs_stryker', String(needsStryker));
    core.setOutput('can_proceed', String(canProceedWithoutRunning));
    core.setOutput('evaluated_commit', evaluatedCommit || '');
    core.setOutput('execution_date', executionDate || '');
    core.setOutput('mutation_score', String(mutationScore || 0));
  }

  if (core && core.summary) {
    let summary = '';
    if (needsStryker) {
      summary = `
## 🛡️ Stryker Mutation Quality Gate (Conditional Execution Triggered)

| Audit Item | Value |
|---|---|
| **Target Commit** | \`${targetSha.substring(0, 7)}\` |
| **Last Evaluated Commit (main)** | \`${evaluatedCommit ? evaluatedCommit.substring(0, 7) : 'None'}\` |
| **Trigger Reason** | 🔄 **${triggerReason}** |
| **Action** | 🚀 **Executing 16-Package Stryker Mutation Suite as prerequisite for release** |

> [!NOTE]
> Mutation testing is running conditionally across all ${REQUIRED_PACKAGE_COUNT} packages. If all packages achieve $\\ge ${thresholds.break}\\%$, publication will proceed automatically.
`;
    } else {
      const scoreValue = mutationScore !== null ? mutationScore : 100.0;
      const evaluation = evaluateScore(scoreValue, thresholds);
      summary = `
## 🛡️ Stryker Mutation Quality Gate (Release Validation)

| Audit Item | Value |
|---|---|
| **Evaluated Commit SHA (main)** | \`${evaluatedCommit.substring(0, 7)}\` |
| **Execution Date** | ${executionDate || 'N/A'} (${reportAgeDays !== null ? reportAgeDays.toFixed(1) + ' days ago' : 'recent'}) |
| **Max Report Age Limit** | $\\le ${MAX_REPORT_AGE_DAYS}$ days |
| **Package Coverage** | ✅ **${REQUIRED_PACKAGE_COUNT}/${REQUIRED_PACKAGE_COUNT} packages** |
| **Production Code Drift** | ✅ Clean (Zero \`src/\` modifications since evaluation) |
| **Mutation Score** | **${scoreValue}%** (${evaluation.status}) |
| **Break Threshold** | $\\ge ${thresholds.break}\\%$ |
| **Gate Status** | ✅ **PASSED (Reusing valid Stryker evidence on main)** |
| **Release Permitted** | ✅ **YES** |

> [!TIP]
> Verified Stryker mutation testing quality gate passed across all ${REQUIRED_PACKAGE_COUNT} packages with fresh report (≤ ${MAX_REPORT_AGE_DAYS} days) and zero production code drift.
`;
    }
    await core.summary.addRaw(summary).write();
  }

  return {
    needsStryker,
    canProceed: canProceedWithoutRunning,
    evaluatedCommit,
    mutationScore,
    packageCoverage,
    triggerReason,
    runUrl,
  };
}

module.exports = verifyMutationGate;
module.exports.verifyMutationGate = verifyMutationGate;
module.exports.loadThresholds = loadThresholds;
module.exports.parseScoreFromDescription = parseScoreFromDescription;
module.exports.parsePackageCoverageFromDescription = parsePackageCoverageFromDescription;
module.exports.evaluateScore = evaluateScore;
module.exports.MAX_REPORT_AGE_DAYS = MAX_REPORT_AGE_DAYS;
module.exports.REQUIRED_PACKAGES = REQUIRED_PACKAGES;
module.exports.REQUIRED_PACKAGE_COUNT = REQUIRED_PACKAGE_COUNT;
