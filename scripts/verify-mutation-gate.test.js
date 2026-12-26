// Copyright © Erickson Lopez. MIT License.
const assert = require('assert');
const fs = require('fs');
const os = require('os');
const path = require('path');
const {
  loadThresholds,
  parseScoreFromDescription,
  parsePackageCoverageFromDescription,
  evaluateScore,
  verifyMutationGate,
  REQUIRED_PACKAGE_COUNT
} = require('./verify-mutation-gate');
const { evaluateReport } = require('./record-stryker-result');

console.log('Running tests for verify-mutation-gate.js & record-stryker-result.js...\n');

const describe = (_name, fn) => fn();
const it = (_name, fn) => fn();

describe('verify-mutation-gate synchronous unit tests', () => {
  // Test 1: loadThresholds from stryker-config.json
  it('loadThresholds loads correct values from stryker-config.json', () => {
    const thresholds = loadThresholds();
    assert.strictEqual(thresholds.high, 100, 'Threshold high should be 100');
    assert.strictEqual(thresholds.low, 98, 'Threshold low should be 98');
    assert.strictEqual(thresholds.break, 95, 'Threshold break should be 95');
    assert.strictEqual(REQUIRED_PACKAGE_COUNT, 16, 'Required package count must be 16');
    console.log('✅ Test 1 Passed: loadThresholds loads 100/98/95 and REQUIRED_PACKAGE_COUNT is 16');
  });

  // Test 2: parseScoreFromDescription & parsePackageCoverageFromDescription
  it('parseScoreFromDescription and parsePackageCoverageFromDescription extract score and package ratio', () => {
    assert.strictEqual(parseScoreFromDescription('Stryker: 100% (240/240 killed) - ✅ HIGH'), 100);
    assert.strictEqual(parseScoreFromDescription('Stryker: 98.5% (200/203 killed) - 🟡 LOW'), 98.5);
    assert.strictEqual(parseScoreFromDescription('Stryker: 95.0% - 🟠 WARNING'), 95.0);
    assert.strictEqual(parseScoreFromDescription('Stryker: 94.2% - ❌ FAILED'), 94.2);
    assert.strictEqual(parseScoreFromDescription(null), null);
    assert.strictEqual(parseScoreFromDescription('No percentage here'), null);

    assert.deepStrictEqual(
      parsePackageCoverageFromDescription('Score: 100.00% (16/16 packages >= 95%) - ✅ HIGH'),
      { passedPackages: 16, totalPackages: 16 }
    );
    assert.deepStrictEqual(
      parsePackageCoverageFromDescription('Score: 99.10% (15/16 packages >= 95%) - ❌ FAILED'),
      { passedPackages: 15, totalPackages: 16 }
    );
    assert.strictEqual(parsePackageCoverageFromDescription('Score: 100.0% - ✅ HIGH'), null);
    console.log('✅ Test 2 Passed: score and package coverage parsers extract accurate values');
  });

  // Test 3: evaluateScore
  it('evaluateScore correctly categorizes scores and break gate', () => {
    const thresholds = { high: 100, low: 98, break: 95 };

    const resHigh = evaluateScore(100, thresholds);
    assert.strictEqual(resHigh.status, '✅ HIGH');
    assert.strictEqual(resHigh.passedBreak, true);

    const resLow = evaluateScore(98.5, thresholds);
    assert.strictEqual(resLow.status, '🟡 LOW');
    assert.strictEqual(resLow.passedBreak, true);

    const resWarn = evaluateScore(96.0, thresholds);
    assert.strictEqual(resWarn.status, '🟠 WARNING');
    assert.strictEqual(resWarn.passedBreak, true);

    const resBreakExact = evaluateScore(95.0, thresholds);
    assert.strictEqual(resBreakExact.status, '🟠 WARNING');
    assert.strictEqual(resBreakExact.passedBreak, true);

    const resFail = evaluateScore(94.9, thresholds);
    assert.strictEqual(resFail.status, '❌ FAILED');
    assert.strictEqual(resFail.passedBreak, false);

    console.log('✅ Test 3 Passed: evaluateScore correctly categorizes scores and break gate');
  });

  // Test 3b: record-stryker-result selects newest report by mtimeMs and rejects 0 total mutants
  it('evaluateReport selects freshest report by mtimeMs descending and rejects 0 mutants', () => {
    const tmpRoot = fs.mkdtempSync(path.join(os.tmpdir(), 'elmt-stryker-test-'));
    try {
      const oldDir = path.join(tmpRoot, '2026-01-01.01-00-00', 'reports');
      const newDir = path.join(tmpRoot, '2026-01-02.01-00-00', 'reports');
      fs.mkdirSync(oldDir, { recursive: true });
      fs.mkdirSync(newDir, { recursive: true });

      const oldReportPath = path.join(oldDir, 'mutation-report.json');
      const newReportPath = path.join(newDir, 'mutation-report.json');

      fs.writeFileSync(oldReportPath, JSON.stringify({
        mutationScore: 80,
        files: { 'a.cs': { mutants: [{ status: 'Killed' }, { status: 'Survived' }] } }
      }));
      fs.writeFileSync(newReportPath, JSON.stringify({
        mutationScore: 100,
        files: { 'a.cs': { mutants: [{ status: 'Killed' }, { status: 'Killed' }] } }
      }));

      const now = new Date();
      const earlier = new Date(now.getTime() - 60_000);
      fs.utimesSync(oldReportPath, earlier, earlier);
      fs.utimesSync(newReportPath, now, now);

      const res = evaluateReport(tmpRoot, 'Core', 'stryker-config.json');
      assert.strictEqual(res.passedGate, true);
      assert.strictEqual(res.score, 100);
      assert.strictEqual(res.total, 2);

      // Zero mutants must fail gate even if mutationScore claims 100
      const zeroDir = path.join(tmpRoot, 'zero');
      fs.mkdirSync(zeroDir, { recursive: true });
      fs.writeFileSync(path.join(zeroDir, 'mutation-report.json'), JSON.stringify({
        mutationScore: 100,
        files: {}
      }));
      const zeroRes = evaluateReport(zeroDir, 'Core', 'stryker-config.json');
      assert.strictEqual(zeroRes.total, 0);
      assert.strictEqual(zeroRes.passedGate, false);
      console.log('✅ Test 3b Passed: record-stryker-result selects newest report and rejects 0 total mutants');
    } finally {
      fs.rmSync(tmpRoot, { recursive: true, force: true });
    }
  });
});

(async () => {
  // Test 4: verifyMutationGate with valid fresh 16/16 evidence on main
  {
    const mockContext = {
      repo: { owner: 'ericksonlopezf', repo: 'dotnet-multitenancy' },
      sha: 'fresh1234567890'
    };

    const freshDate = new Date().toISOString();

    const mockGithub = {
      rest: {
        repos: {
          listCommits: async () => ({
            data: [{ sha: 'fresh1234567890' }]
          }),
          getCombinedStatusForRef: async ({ ref }) => {
            if (ref === 'fresh1234567890') {
              return {
                data: {
                  statuses: [
                    {
                      context: 'mutation-testing/stryker',
                      state: 'success',
                      description: 'Score: 100.00% (16/16 packages >= 95%) - ✅ HIGH',
                      updated_at: freshDate,
                      target_url: 'https://github.com/ericksonlopezf/dotnet-multitenancy/actions/runs/12345'
                    }
                  ]
                }
              };
            }
            return { data: { statuses: [] } };
          }
        }
      }
    };

    const outputs = {};
    const mockCore = {
      setOutput: (k, v) => { outputs[k] = v; }
    };

    const res = await verifyMutationGate({ github: mockGithub, context: mockContext, core: mockCore });
    assert.strictEqual(res.needsStryker, false, 'Should not need Stryker when valid 16/16 evidence exists');
    assert.strictEqual(res.canProceed, true, 'Should allow publication without re-running Stryker');
    assert.strictEqual(outputs.needs_stryker, 'false');
    assert.strictEqual(outputs.can_proceed, 'true');
    console.log('✅ Test 4 Passed: verifyMutationGate reuses valid fresh 16/16 Stryker evidence on main');
  }

  // Test 4b: Incomplete package coverage (e.g. 8/8 or 15/16) -> fails closed (needs_stryker = true)
  {
    const mockContext = {
      repo: { owner: 'ericksonlopezf', repo: 'dotnet-multitenancy' },
      sha: 'partial12345678'
    };
    const freshDate = new Date().toISOString();
    const mockGithub = {
      rest: {
        repos: {
          listCommits: async () => ({ data: [{ sha: 'partial12345678' }] }),
          getCombinedStatusForRef: async () => ({
            data: {
              statuses: [
                {
                  context: 'mutation-testing/stryker',
                  state: 'success',
                  description: 'Score: 100.0% (15/16 packages >= 95%) - ✅ HIGH',
                  updated_at: freshDate
                }
              ]
            }
          })
        }
      }
    };
    const res = await verifyMutationGate({ github: mockGithub, context: mockContext, core: { setOutput: () => {} } });
    assert.strictEqual(res.needsStryker, true, 'Partial package run (15/16) must trigger full Stryker run');
    assert.strictEqual(res.canProceed, false);
    console.log('✅ Test 4b Passed: Incomplete package coverage (15/16) fails closed');
  }

  // Test 5: Condition 1 - No prior run on main -> needs_stryker = true
  {
    const mockContext = {
      repo: { owner: 'ericksonlopezf', repo: 'dotnet-multitenancy' },
      sha: 'notfound123'
    };

    const mockGithub = {
      rest: {
        repos: {
          listCommits: async () => ({ data: [] }),
        },
        actions: {
          listWorkflowRuns: async () => ({ data: { workflow_runs: [] } })
        }
      }
    };

    const outputs = {};
    const mockCore = {
      setOutput: (k, v) => { outputs[k] = v; }
    };

    const res = await verifyMutationGate({ github: mockGithub, context: mockContext, core: mockCore });
    assert.strictEqual(res.needsStryker, true, 'Condition 1: Must trigger Stryker when no evidence is found');
    assert.strictEqual(res.canProceed, false);
    assert.strictEqual(outputs.needs_stryker, 'true');
    assert.strictEqual(outputs.can_proceed, 'false');
    console.log('✅ Test 5 Passed: Condition 1 (No Prior Run) triggers needs_stryker');
  }

  // Test 5b: Workflow fallback never skips latest failed runs[0] in favor of older successful runs[1]
  {
    const mockContext = {
      repo: { owner: 'ericksonlopezf', repo: 'dotnet-multitenancy' },
      sha: 'latestFailedSha'
    };
    const freshDate = new Date().toISOString();
    const mockGithub = {
      rest: {
        repos: {
          listCommits: async () => ({ data: [] }),
        },
        actions: {
          listWorkflowRuns: async () => ({
            data: {
              workflow_runs: [
                { id: 202, head_sha: 'latestFailedSha', conclusion: 'failure', updated_at: freshDate, html_url: 'https://example/202' },
                { id: 201, head_sha: 'latestFailedSha', conclusion: 'success', updated_at: freshDate, html_url: 'https://example/201' }
              ]
            }
          })
        }
      }
    };
    const res = await verifyMutationGate({ github: mockGithub, context: mockContext, core: { setOutput: () => {} } });
    assert.strictEqual(res.needsStryker, true, 'Must not skip latest failed runs[0] in favor of older successful runs[1]');
    assert.strictEqual(res.canProceed, false);
    console.log('✅ Test 5b Passed: Latest failed workflow run runs[0] is never skipped');
  }

  // Test 6: Condition 2 - Expired report (> 7 days TTL) -> needs_stryker = true
  {
    const mockContext = {
      repo: { owner: 'ericksonlopezf', repo: 'dotnet-multitenancy' },
      sha: 'expired123'
    };

    const oldDate = new Date(Date.now() - 26 * 24 * 60 * 60 * 1000).toISOString();

    const mockGithub = {
      rest: {
        repos: {
          listCommits: async () => ({
            data: [{ sha: 'expired123' }]
          }),
          getCombinedStatusForRef: async () => ({
            data: {
              statuses: [
                {
                  context: 'mutation-testing/stryker',
                  state: 'success',
                  description: 'Score: 100.0% (16/16 packages >= 95%) - ✅ HIGH',
                  updated_at: oldDate,
                  target_url: 'https://github.com/ericksonlopezf/dotnet-multitenancy/actions/runs/999'
                }
              ]
            }
          })
        }
      }
    };

    const outputs = {};
    const mockCore = {
      setOutput: (k, v) => { outputs[k] = v; }
    };

    const res = await verifyMutationGate({ github: mockGithub, context: mockContext, core: mockCore });
    assert.strictEqual(res.needsStryker, true, 'Condition 2: Expired report must trigger Stryker');
    assert.strictEqual(res.canProceed, false);
    assert.strictEqual(outputs.needs_stryker, 'true');
    assert.strictEqual(outputs.can_proceed, 'false');
    console.log('✅ Test 6 Passed: Condition 2 (TTL Expired) triggers needs_stryker');
  }

  // Test 7: Condition 3 - Production code drift in src/ -> needs_stryker = true
  {
    const mockContext = {
      repo: { owner: 'ericksonlopezf', repo: 'dotnet-multitenancy' },
      sha: 'targetSha789'
    };

    const freshDate = new Date().toISOString();

    const mockGithub = {
      rest: {
        repos: {
          listCommits: async () => ({
            data: [{ sha: 'baseSha123' }]
          }),
          getCombinedStatusForRef: async () => ({
            data: {
              statuses: [
                {
                  context: 'mutation-testing/stryker',
                  state: 'success',
                  description: 'Score: 100.0% (16/16 packages >= 95%) - ✅ HIGH',
                  updated_at: freshDate,
                  target_url: 'https://github.com/ericksonlopezf/dotnet-multitenancy/actions/runs/1000'
                }
              ]
            }
          }),
          compareCommits: async () => ({
            data: {
              status: 'ahead',
              files: [
                { filename: 'src/EricksonLopez.MultiTenancy/TenantContext.cs' },
                { filename: 'README.md' }
              ]
            }
          })
        }
      }
    };

    const outputs = {};
    const mockCore = {
      setOutput: (k, v) => { outputs[k] = v; }
    };

    const res = await verifyMutationGate({ github: mockGithub, context: mockContext, core: mockCore });
    assert.strictEqual(res.needsStryker, true, 'Condition 3: Code drift in src/ must trigger Stryker');
    assert.strictEqual(res.canProceed, false);
    assert.strictEqual(outputs.needs_stryker, 'true');
    console.log('✅ Test 7 Passed: Condition 3 (Production Code Drift) triggers needs_stryker');
  }

  // Test 7b: Condition 3 - compareCommits throws / 300-file truncation / behind status -> fails closed
  {
    const mockContext = {
      repo: { owner: 'ericksonlopezf', repo: 'dotnet-multitenancy' },
      sha: 'targetShaError'
    };
    const freshDate = new Date().toISOString();

    const makeMock = (compareFn) => ({
      rest: {
        repos: {
          listCommits: async () => ({ data: [{ sha: 'baseSha123' }] }),
          getCombinedStatusForRef: async () => ({
            data: {
              statuses: [{
                context: 'mutation-testing/stryker',
                state: 'success',
                description: 'Score: 100.0% (16/16 packages >= 95%) - ✅ HIGH',
                updated_at: freshDate
              }]
            }
          }),
          compareCommits: compareFn
        }
      }
    });

    const errRes = await verifyMutationGate({
      github: makeMock(async () => { throw new Error('GitHub API 502'); }),
      context: mockContext,
      core: { setOutput: () => {} }
    });
    assert.strictEqual(errRes.needsStryker, true, 'compareCommits error must fail closed');

    const truncFiles = Array.from({ length: 300 }, (_, i) => ({ filename: `docs/doc-${i}.md` }));
    const truncRes = await verifyMutationGate({
      github: makeMock(async () => ({ data: { status: 'ahead', files: truncFiles } })),
      context: mockContext,
      core: { setOutput: () => {} }
    });
    assert.strictEqual(truncRes.needsStryker, true, '300-file truncation must fail closed');

    const behindRes = await verifyMutationGate({
      github: makeMock(async () => ({ data: { status: 'behind', files: [] } })),
      context: mockContext,
      core: { setOutput: () => {} }
    });
    assert.strictEqual(behindRes.needsStryker, true, 'behind commit status must fail closed');
    console.log('✅ Test 7b Passed: Condition 3 fails closed on compareCommits error, 300-file truncation, and behind status');
  }

  // Test 8: Condition 4 - Prior run below break threshold (< 95%) -> needs_stryker = true
  {
    const mockContext = {
      repo: { owner: 'ericksonlopezf', repo: 'dotnet-multitenancy' },
      sha: 'failedScore123'
    };

    const freshDate = new Date().toISOString();

    const mockGithub = {
      rest: {
        repos: {
          listCommits: async () => ({
            data: [{ sha: 'failedScore123' }]
          }),
          getCombinedStatusForRef: async () => ({
            data: {
              statuses: [
                {
                  context: 'mutation-testing/stryker',
                  state: 'failure',
                  description: 'Score: 92.4% (16/16 packages >= 95%) - ❌ FAILED',
                  updated_at: freshDate,
                  target_url: 'https://github.com/ericksonlopezf/dotnet-multitenancy/actions/runs/1001'
                }
              ]
            }
          })
        }
      }
    };

    const outputs = {};
    const mockCore = {
      setOutput: (k, v) => { outputs[k] = v; }
    };

    const res = await verifyMutationGate({ github: mockGithub, context: mockContext, core: mockCore });
    assert.strictEqual(res.needsStryker, true, 'Condition 4: Failed threshold must trigger Stryker');
    assert.strictEqual(res.canProceed, false);
    assert.strictEqual(outputs.needs_stryker, 'true');
    console.log('✅ Test 8 Passed: Condition 4 (Score Regression / Gate Failure) triggers needs_stryker');
  }

  // Test 9: skip_mutation_gate emergency bypass
  {
    process.env.SKIP_MUTATION_GATE = 'true';
    const mockContext = {
      repo: { owner: 'ericksonlopezf', repo: 'dotnet-multitenancy' },
      sha: 'bypass123'
    };

    const outputs = {};
    const mockCore = {
      setOutput: (k, v) => { outputs[k] = v; }
    };

    const res = await verifyMutationGate({ github: {}, context: mockContext, core: mockCore });
    assert.strictEqual(res.needsStryker, false);
    assert.strictEqual(res.canProceed, true);
    assert.strictEqual(res.bypassed, true);
    delete process.env.SKIP_MUTATION_GATE;
    console.log('✅ Test 9 Passed: skip_mutation_gate bypass functions correctly');
  }

  console.log('\n🎉 ALL MUTATION QUALITY GATE TESTS PASSED!\n');
})();
