import { strict as assert } from 'node:assert'
import { chromium } from 'playwright'
import { URI } from 'otpauth'

const browser = await chromium.launch()

try {
  for (const org of [false, true]) {
    const site = 'https://localhost:' + (org ? 5173 : 5174)
    const port = org ? 8182 : 8181
    const page = await browser.newPage({ baseURL: site, ignoreHTTPSErrors: true })
    page.setDefaultTimeout(15000)
    const errors = []
    page.on('pageerror', error => errors.push(error.name))
    try {
      await checkRoutes(page, org)
      await addAuthenticator(page)
      await exercise(page, org, port)
      assert.deepEqual(errors, [])
      console.log(site, 'passed enrollment, sign-in, authorization, rename and removal')
    } catch (error) {
      console.error(site, 'failed at', new URL(page.url()).pathname, errors)
      throw error
    } finally {
      await page.close()
    }
  }
} finally {
  await browser.close()
}

async function checkRoutes(page, org) {
  const paths = ['/auth/callback', '/auth/confirm', ...(org ? [] : ['/admin/users', '/admin/roles'])]
  for (const path of paths) {
    for (const navigate of [() => page.goto(path), () => page.reload()]) {
      const response = await navigate()
      assert.equal(response.status(), 200)
      assert.match(response.headers()['content-type'], /text\/html/)
      assert.match(await response.text(), org ? /id="root"/ : /id="app"/)
    }
  }
}

async function addAuthenticator(page) {
  const cdp = await page.context().newCDPSession(page)
  await cdp.send('WebAuthn.enable')
  await cdp.send('WebAuthn.addVirtualAuthenticator', {
    options: {
      protocol: 'ctap2', transport: 'internal', hasResidentKey: true,
      hasUserVerification: true, isUserVerified: true, automaticPresenceSimulation: true,
    },
  })
}

async function authorize(page, org) {
  if (!org) {
    await page.goto('/authorize')
    await page.getByRole('button', { name: 'Start authorization' }).click()
  }

  const allow = page.getByRole('button', { name: 'Allow access' })
  const landing = org ? '/dashboard' : '/'
  await Promise.race([allow.waitFor(), page.waitForURL(landing)])
  if (await allow.isVisible()) await allow.click()
  await page.waitForURL(landing)
  await page.getByRole('button', { name: 'Sign out' }).first().waitFor()
}

async function enableMfa(page, response) {
  await page.goto('/mfa-setup')
  const enrollment = response('/auth/mfa/enroll', 'POST')
  await page.getByRole('button', { name: 'Start Setup' }).click()
  const setup = await enrollment
  assert.ok(setup.ok())
  const authenticator = URI.parse((await setup.json()).authenticatorUri)
  const code = page.locator('#verification-code')
  await code.waitFor()
  await code.fill(authenticator.generate())
  const verification = response('/auth/mfa/verify', 'POST')
  await page.getByRole('button', { name: 'Verify & Enable MFA' }).click()
  const result = await verification
  assert.ok(result.ok())
  await page.getByRole('button', { name: 'Show Recovery Codes' }).waitFor()
  return (await result.json()).recoveryCodes[0]
}

async function completeMfa(page, response, port, recoveryCode) {
  await page.waitForURL('/mfa')
  const account = await page.request.get('https://localhost:' + port + '/users/me/passkeys')
  assert.equal(account.status(), 401)
  await page.locator('#method').selectOption('recovery')
  await page.locator('#code').fill(recoveryCode)
  const verification = response('/auth/mfa/verify', 'POST')
  await page.getByRole('button', { name: 'Verify', exact: true }).click()
  assert.ok((await verification).ok())
  await page.waitForURL('/')
  console.log('Passkey sign-in required MFA before opening an account session')
}

async function exercise(page, org, port) {
  const button = name => page.getByRole('button', { name, exact: true })
  const response = (path, method) => page.waitForResponse(r =>
    new URL(r.url()).pathname === path && r.request().method() === method)
  const signIn = button('Sign in with a passkey')
  const manage = async () => {
    if (!org) await page.goto('/profile')
    await page.getByRole('heading', { name: 'Passkeys' }).waitFor()
  }
  await page.goto('/login')
  await signIn.waitFor()
  await page.getByLabel('Email', { exact: true }).fill('pilot' + port + '@example.com')
  await page.getByLabel('Password', { exact: true }).fill(process.env.PILOT_PASSWORD)
  await button('Sign in').click()
  if (org) await authorize(page, org)
  else await page.waitForURL('/')
  await manage()

  const name = 'Test device ' + Date.now()
  await page.locator('#passkey-name').fill(name)
  await button('Add passkey').click()
  const row = page.getByRole('listitem').filter({ hasText: name })
  await row.waitFor()
  const recoveryCode = org ? undefined : await enableMfa(page, response)

  const logout = response('/auth/logout', 'POST')
  await button('Sign out').first().click()
  assert.ok((await logout).ok())
  await button('Sign out').first().waitFor({ state: 'hidden' })
  await page.goto('/login')
  const assertion = response('/auth/passkeys/authentication', 'POST')
  const token = response('/connect/token', 'POST')
  await signIn.press('Enter')
  const login = await assertion
  assert.ok(login.ok())
  if (!org) {
    assert.equal((await login.json()).requiresTwoFactor, true)
    await completeMfa(page, response, port, recoveryCode)
  }
  await authorize(page, org)
  assert.ok((await token).ok())
  await manage()

  await row.getByRole('button', { name: 'Rename' }).click()
  const field = page.getByRole('listitem').getByRole('textbox')
  assert.ok(await field.evaluate(node => document.activeElement === node))
  await field.fill(name + ' renamed')
  await button('Save').click()
  await page.getByText(name + ' renamed', { exact: true }).waitFor()
  page.once('dialog', dialog => dialog.accept())
  await row.getByRole('button', { name: 'Remove' }).click()
  await page.getByText('Passkey removed from this account.').waitFor()
  await page.reload()
  await page.locator('#passkey-name').waitFor()
  assert.equal(await row.count(), 0)

  if (!org) {
    await page.goto('/admin/users')
    const user = page.getByRole('link', { name: 'pilot8181@example.com' })
    await user.waitFor()
    await page.reload()
    await user.click()
    await button('Revoke all passkeys').waitFor()
    await page.reload()
    await button('Revoke all passkeys').waitFor()
  }

  await button('Sign out').first().click()
  await button('Sign out').first().waitFor({ state: 'hidden' })
  await page.goto('/login')
  const removed = response('/auth/passkeys/authentication', 'POST')
  await signIn.click()
  assert.equal((await removed).status(), 400)
  await page.getByRole('alert').waitFor()
  await button('Sign in').waitFor()
}
