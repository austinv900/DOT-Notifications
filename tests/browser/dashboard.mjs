import { chromium } from 'playwright';
import assert from 'node:assert/strict';

const base = 'http://dotnotify-ui:8080';
const browser = await chromium.launch();
const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
const page = await context.newPage();
page.setDefaultTimeout(15000);
const problems = [];
page.on('console', m => { if (m.type() === 'error' && !m.text().includes('404')) problems.push(m.text()); });
page.on('pageerror', e => problems.push(String(e)));
const shot = (name, fullPage = true) => page.screenshot({ path: `/shots/${name}.png`, fullPage });
const step = async (name, run) => {
  try { await run(); console.log('ok  ', name); }
  catch (e) { await shot('failure'); console.log('FAIL', name); console.log(problems); throw e; }
};
const choose = async (label, option) => {
  await page.locator('.mud-dialog div.mud-input-control.mud-select').filter({ has: page.locator('label', { hasText: new RegExp(`^${label}$`) }) }).click();
  await page.locator('.mud-popover-open .mud-list-item', { hasText: option }).first().click();
};
const toast = text => page.locator('.mud-snackbar', { hasText: text }).first().waitFor();

for (let i = 0; ; i++) {
  try { if ((await fetch(base + '/healthz')).ok) break; } catch { }
  if (i > 60) throw new Error('The app did not start');
  await new Promise(r => setTimeout(r, 1000));
}

await step('conditions show live passes without signing in', async () => {
  await page.goto(base);
  await page.getByText('Snoqualmie Pass').first().waitFor();
  await page.getByText('Lookout Pass').first().waitFor();
  await page.getByText('Santiam Pass').first().waitFor();
  assert.ok(await page.locator('.card').count() > 16);
  await shot('conditions');
  await page.getByLabel('Filter by pass or road').fill('us 2');
  await page.locator('.card').filter({ hasText: 'Stevens Pass' }).waitFor();
  await page.waitForFunction(() => document.querySelectorAll('.card').length < 16);
});
await step('protected pages and login redirect', async () => {
  for (const path of ['/servers', '/servers/100', '/plugins']) {
    const r = await context.request.get(base + path, { maxRedirects: 0 });
    assert.equal(r.status(), 302, path);
    assert.match(r.headers().location, /\/login\?ReturnUrl=/);
  }
  const r = await context.request.get(base + '/login?returnUrl=https://evil.example', { maxRedirects: 0 });
  const to = new URL(r.headers().location);
  assert.equal(to.host, 'discord.com');
  assert.equal(to.searchParams.get('redirect_uri'), base + '/signin-discord');
  assert.match(to.searchParams.get('scope'), /guilds/);
  assert.equal((await context.request.post(base + '/logout', { maxRedirects: 0 })).status(), 400);
});
await step('server list with invite link', async () => {
  await page.goto(base + '/test-login?user=1');
  await page.getByText('Cascade Overlanders').waitFor();
  const href = await page.getByRole('link', { name: 'Add bot' }).getAttribute('href');
  assert.match(href, /guild_id=300/); assert.match(href, /permissions=84992/);
  await shot('servers');
});
await step('add a notification', async () => {
  await page.getByRole('link', { name: 'Manage' }).click();
  await page.getByRole('button', { name: 'Add notification' }).click();
  await choose('What to post', 'WSDOT mountain passes');
  await choose('Passes', 'Snoqualmie Pass');
  await page.locator('.mud-popover-open .mud-list-item', { hasText: 'Stevens Pass' }).click();
  await page.locator('.mud-dialog-title').click(); // Closes the list.
  await choose('Channel', '#pass-reports');
  await choose('How serious', 'Traction tires advised or worse');
  await choose('Ping a role', '@Drivers');
  await shot('dialog', false);
  await page.getByRole('button', { name: 'Save' }).click();
  await toast('Notification saved');
  const item = page.locator('.item', { hasText: 'Snoqualmie' }).first();
  assert.match(await item.innerText(), /Snoqualmie Pass I-90, Stevens Pass US 2 to #pass-reports|Stevens Pass US 2, Snoqualmie Pass I-90 to #pass-reports/);
  assert.match(await item.innerText(), /Pings @Drivers/);
});
await step('edit keeps the saved choices', async () => {
  await page.getByRole('button', { name: 'Edit' }).click();
  await page.waitForFunction(() => {
    const values = [...document.querySelectorAll('.mud-dialog input')].map(i => i.value);
    return ['Snoqualmie Pass I-90, Stevens Pass US 2', '#pass-reports', 'Traction tires advised or worse', '@Drivers'].every(v => values.includes(v));
  });
  await choose('Channel', '#general');
  await page.getByRole('button', { name: 'Save' }).click();
  await page.locator('.item', { hasText: '#general' }).waitFor();
});
await step('test, pause and turn a command off', async () => {
  await page.getByRole('button', { name: 'Send test' }).click();
  await toast('Test message posted');
  assert.match((await (await context.request.get(base + '/test-sent')).json())[0], /^102: Test notification/);
  await page.getByRole('button', { name: 'Pause' }).click();
  await page.getByText('Paused', { exact: true }).waitFor();
  await page.locator('.item', { hasText: '/roads' }).locator('input').click();
  await page.waitForFunction(() => !document.querySelector('[aria-label="/roads"]')?.checked && !document.querySelector('.item [aria-label="/roads"][disabled]'));
  await shot('server');
  await page.reload();
  await page.locator('.item', { hasText: '/roads' }).waitFor();
  assert.equal(await page.locator('.item', { hasText: '/roads' }).locator('input').isChecked(), false);
});
await step('upload, start, configure and remove a plugin', async () => {
  await page.goto(base + '/plugins');
  await page.getByText('Washington (WSDOT)').first().waitFor();
  await page.getByText('Idaho (ITD)').first().waitFor();
  await page.getByText('Oregon (ODOT)').first().waitFor();
  await page.getByLabel('Plugin password').fill('wrong password');
  await page.locator('input[type=file]').setInputFiles('/files/sample.zip');
  await toast("That password isn't right");
  await page.getByLabel('Plugin password').fill('correct horse battery');
  await page.waitForFunction(() => { const i = document.querySelector('input[type=file]'); return i && !i.disabled && i.files.length === 0; });
  await page.locator('input[type=file]').setInputFiles('/files/sample.zip');
  await page.getByText('is uploaded but not running yet').waitFor();
  await shot('plugins-staged');
  const sample = page.locator('.item', { hasText: 'SHA-256' });
  await sample.getByRole('button', { name: 'Start 1.0.0' }).click();
  await toast('The plugin is running.');
  await page.getByText('Commands: /sample').waitFor();
  await sample.getByRole('button', { name: 'Settings' }).click();
  await page.getByLabel('Greeting').fill('Howdy');
  await page.getByRole('button', { name: 'Save and restart plugin' }).click();
  await toast('Saved, and the plugin restarted.');
  await shot('plugins');
  await sample.getByRole('button', { name: 'Remove' }).click();
  await page.locator('.mud-dialog').getByRole('button', { name: 'Remove' }).click();
  await toast('The plugin is removed.');
});
await step('phone and dark layouts do not overflow', async () => {
  for (const scheme of ['light', 'dark']) {
    await page.emulateMedia({ colorScheme: scheme });
    await page.setViewportSize({ width: 390, height: 844 });
    for (const [name, path] of [['conditions', '/'], ['servers', '/servers'], ['server', '/servers/100'], ['plugins', '/plugins']]) {
      await page.goto(base + path);
      await page.locator('.card, .item').first().waitFor();
      await page.waitForTimeout(400);
      assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), `${path} scrolls sideways`);
      await shot(`phone-${scheme}-${name}`, false);
    }
  }
});
await step("someone else can't open the server or plugins, and sign out works", async () => {
  await page.emulateMedia({ colorScheme: 'dark' });
  await page.setViewportSize({ width: 1280, height: 900 });
  await page.goto(base + '/');
  await page.locator('.card').first().waitFor();
  await page.waitForTimeout(400);
  await shot('dark-conditions', false);
  await page.goto(base + '/test-login?user=2');
  await page.goto(base + '/servers/100');
  await page.getByText("You can't open this server").waitFor();
  await page.goto(base + '/plugins');
  await page.getByText('Only the bot owner can open this page').waitFor();
  await page.getByRole('button', { name: 'Sign out' }).click();
  await page.getByRole('link', { name: 'Sign in' }).waitFor();
});
assert.deepEqual(problems, []);
await browser.close();
console.log('All browser checks passed');
