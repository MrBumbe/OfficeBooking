// Takes desktop (1440x900) + mobile (390x844) screenshots of the given pages and reports browser
// console errors, page errors and failed sub-resource requests. Exit code 1 when any were found.
// Usage: node screenshot.mjs --base-url http://localhost:5094 --out ../../screenshots --pages "home=/,style=/Dev/StyleGuide"
//        [--channel msedge|chrome|chromium] [--headed] [--impersonate "DOMAIN\test.user1"]
//        [--username "DOMAIN\jdoe"] [--host-map "host.example=127.0.0.1:8443"] [--prefix lab-user]
// --username signs in with explicit Windows credentials (NTLM/Negotiate challenge answered by the browser); the
// password is read from the environment variable OB_SCREENSHOT_PASSWORD, never from the command line.
// --host-map sends requests for a host name to another address (e.g. an SSH tunnel) while keeping the URL/SNI.
// Without --impersonate the browser signs in with the current Windows account (Negotiate; the base URL's host is
// allow-listed for integrated auth). --impersonate sends the dev impersonation header (Development/Testing only).
import { chromium } from 'playwright-core';
import { mkdir } from 'node:fs/promises';
import path from 'node:path';

const args = parseArgs(process.argv.slice(2));
const baseUrl = (args['base-url'] ?? 'http://localhost:5094').replace(/\/$/, '');
const outDir = path.resolve(args.out ?? 'screenshots');
const channel = args.channel ?? 'msedge';
const pages = (args.pages ?? 'home=/').split(',').map(p => {
  // Split on the first '=' only: the URL may carry a query string with more of them.
  const eq = p.indexOf('=');
  const [name, url] = eq > 0 && !p.startsWith('/') ? [p.slice(0, eq), p.slice(eq + 1)] : [p.replace(/\W+/g, '_') || 'home', p];
  return { name: name.trim(), url: url.trim() };
});

const viewports = [
  { label: 'desktop', options: { viewport: { width: 1440, height: 900 } } },
  { label: 'mobile', options: { viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true, deviceScaleFactor: 2 } },
];

await mkdir(outDir, { recursive: true });
const impersonate = typeof args.impersonate === 'string' ? args.impersonate : undefined;
const username = typeof args.username === 'string' ? args.username : undefined;
const prefix = typeof args.prefix === 'string' ? `${args.prefix}-` : '';
if (username && !process.env.OB_SCREENSHOT_PASSWORD) throw new Error('--username needs OB_SCREENSHOT_PASSWORD');
const launchArgs = [];
// Explicit credentials: do NOT allow-list the host, otherwise the browser first tries the current Windows account.
if (!username) launchArgs.push(`--auth-server-allowlist=${new URL(baseUrl).hostname}`);
if (typeof args['host-map'] === 'string') {
  const [host, target] = args['host-map'].split('=');
  launchArgs.push(`--host-resolver-rules=MAP ${host} ${target}`);
}
const browser = await chromium.launch({
  channel: channel === 'chromium' ? undefined : channel,
  headless: !args.headed,
  args: launchArgs,
});
const problems = [];

try {
  for (const vp of viewports) {
    const context = await browser.newContext({
      ...vp.options,
      ignoreHTTPSErrors: true,
      extraHTTPHeaders: impersonate ? { 'X-Dev-Impersonate': impersonate } : undefined,
      httpCredentials: username ? { username, password: process.env.OB_SCREENSHOT_PASSWORD } : undefined,
    });
    for (const p of pages) {
      const page = await context.newPage();
      const tag = `${p.name}/${vp.label}`;
      page.on('console', msg => {
        if (msg.type() !== 'error') return;
        // Chromium logs the document's own (intentional) error status as "Failed to load resource" – skip that one.
        const isOwnStatus = msg.text().startsWith('Failed to load resource') && msg.location().url === page.url();
        if (!isOwnStatus) problems.push(`${tag}: console error: ${msg.text()}`);
      });
      page.on('pageerror', err => problems.push(`${tag}: page error: ${err.message}`));
      page.on('requestfailed', req => problems.push(`${tag}: request failed: ${req.url()} (${req.failure()?.errorText})`));
      page.on('response', res => {
        // The document itself may intentionally be 404/403 (error pages); sub-resources must not fail.
        if (res.status() >= 400 && res.request().resourceType() !== 'document') {
          problems.push(`${tag}: HTTP ${res.status()} for ${res.url()}`);
        }
      });

      const response = await page.goto(baseUrl + p.url, { waitUntil: 'networkidle' });
      await page.evaluate(() => document.fonts.ready);
      const file = path.join(outDir, `${prefix}${p.name}-${vp.label}.png`);
      await page.screenshot({ path: file, fullPage: true });
      console.log(`${String(response?.status() ?? '???').padEnd(4)} ${tag.padEnd(28)} -> ${file}`);
      await page.close();
    }
    await context.close();
  }
} finally {
  await browser.close();
}

if (problems.length > 0) {
  console.error(`\n${problems.length} problem(s):`);
  for (const line of problems) console.error(`  - ${line}`);
  process.exit(1);
}
console.log('\nNo console errors or failed requests.');

function parseArgs(argv) {
  const result = {};
  for (let i = 0; i < argv.length; i++) {
    if (!argv[i].startsWith('--')) continue;
    const key = argv[i].slice(2);
    const next = argv[i + 1];
    if (next === undefined || next.startsWith('--')) result[key] = true;
    else { result[key] = next; i++; }
  }
  return result;
}
