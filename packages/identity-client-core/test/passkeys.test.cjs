const test = require('node:test')
const assert = require('node:assert/strict')
const { IdentityAuthManager, isPasskeySupported } = require('../dist/index.js')

function setup(t, respond, credentials = {}) {
  const values = {
    window: { isSecureContext: true, PublicKeyCredential: {} },
    navigator: { credentials: { create: async () => null, get: async () => null, ...credentials } },
    fetch: async (url, init) => {
      const result = await respond(new URL(url).pathname, init)
      return result instanceof Response ? result : result ? Response.json(result) : new Response(null, { status: 204 })
    },
  }
  for (const [name, value] of Object.entries(values)) {
    const original = Object.getOwnPropertyDescriptor(globalThis, name)
    Object.defineProperty(globalThis, name, { value, configurable: true })
    t.after(() => {
      if (original) Object.defineProperty(globalThis, name, original)
      else delete globalThis[name]
    })
  }
  return new IdentityAuthManager({
    clientId: 'test', apiBase: 'https://identity.example', redirectUri: 'https://app.example/callback',
    tokenStorage: 'memory', autoRefresh: false,
  })
}

const keys = '/users/me/passkeys'
const auth = '/auth/passkeys/authentication'
const key = { id: 'key-1', name: 'Laptop', concurrencyStamp: 'v1' }
const options = { challenge: 'AQI', allowCredentials: [{ id: '-_8', type: 'public-key' }] }
const credential = { type: 'public-key', toJSON: () => ({ id: 'native' }) }

test('discovery stays off on an old host or an unsupported browser', async t => {
  let requests = 0
  const { passkeys } = setup(t, () => {
    requests++
    return new Response(null, { status: 404 })
  })
  assert.equal((await passkeys.configuration()).enabled, false)
  window.isSecureContext = false
  assert.equal(isPasskeySupported(), false)
  assert.equal((await passkeys.configuration()).enabled, false)
  await assert.rejects(passkeys.login(), /unavailable/)
  assert.equal(requests, 1)
})

test('login uses native credential JSON and publishes a login only after the application cookie works', async t => {
  const events = []
  const manager = setup(t, (path, init) => {
    assert.equal(init.credentials, 'include')
    assert.equal(init.headers.Authorization, undefined)
    if (path === '/users/me') return { id: 'pilot' }
    assert.equal(init.headers['X-Identity-Passkey'], '1')
    if (path === auth + '/options') return options
    assert.equal(path, auth)
    assert.deepEqual(JSON.parse(init.body), { clientId: 'test', credential: { id: 'native' } })
    return { clientId: 'test', authenticationMethod: 'passkey' }
  }, { get: async ({ publicKey }) => {
    assert.equal(publicKey.challenge, 'native parse')
    return credential
  } })
  window.PublicKeyCredential.parseRequestOptionsFromJSON = () => ({ challenge: 'native parse' })
  manager.addEventListener(event => events.push(event))
  await manager.passkeys.login()
  assert.deepEqual(events, [{ type: 'login', user: { id: 'pilot' } }])
})

test('manual WebAuthn conversion keeps an MFA challenge pending', async t => {
  const events = []
  const manager = setup(t, (path, init) => {
    if (path === auth + '/options') return options
    assert.equal(path, auth)
    assert.deepEqual(JSON.parse(init.body).credential.response,
      { clientDataJSON: 'AQI', authenticatorData: 'AQI', signature: 'AQI', userHandle: null })
    return { requiresTwoFactor: true, methods: ['recovery'] }
  }, { get: async ({ publicKey: { challenge, allowCredentials } }) => {
    assert.deepEqual([...new Uint8Array(allowCredentials[0].id)], [251, 255])
    return { type: 'public-key', id: 'test', rawId: challenge, getClientExtensionResults: () => ({}),
      response: { clientDataJSON: challenge, authenticatorData: challenge, signature: challenge } }
  } })
  manager.addEventListener(event => events.push(event))
  assert.deepEqual(await manager.passkeys.login(), { requiresTwoFactor: true, methods: ['recovery'] })
  assert.deepEqual(events, [])
})

test('enrollment, listing and edits use cookie credentials and optimistic concurrency', async t => {
  const { passkeys } = setup(t, (path, init) => {
    assert.equal(init.credentials, 'include')
    assert.equal(init.headers.Authorization, undefined)
    if (path === '/auth/passkeys/configuration') return { enabled: true, maxPasskeysPerUser: 3 }
    if (path === keys && !init.method) return [key]
    assert.equal(init.headers['X-Identity-Passkey'], '1')
    if (path === keys + '/creation/options')
      return { user: { id: 'AQI' }, challenge: 'AQI', excludeCredentials: [{ id: '-_8' }] }
    if (path === keys) {
      const body = JSON.parse(init.body)
      assert.equal(body.name, 'Laptop')
      assert.equal(body.credential.response.attestationObject, 'AQI')
      assert.deepEqual(body.credential.response.transports, ['internal'])
      return key
    }
    assert.equal(path, keys + '/' + key.id)
    if (init.method === 'PUT') assert.deepEqual(JSON.parse(init.body), { name: 'Desk', concurrencyStamp: 'v1' })
    else assert.equal(init.headers['If-Match'], '"v1"')
  }, { create: async ({ publicKey: { user, challenge, excludeCredentials } }) => {
    assert.deepEqual([...new Uint8Array(user.id)], [1, 2])
    assert.deepEqual([...new Uint8Array(excludeCredentials[0].id)], [251, 255])
    return { type: 'public-key', id: 'test', rawId: challenge, getClientExtensionResults: () => ({}),
      response: { clientDataJSON: challenge, attestationObject: challenge, getTransports: () => ['internal'] } }
  } })
  assert.equal((await passkeys.configuration()).maxPasskeysPerUser, 3)
  assert.deepEqual(await passkeys.create('Laptop'), key)
  assert.deepEqual(await passkeys.list(), [key])
  await passkeys.rename(key, 'Desk')
  await passkeys.remove(key)
})

test('a dismissed prompt never submits an assertion', async t => {
  const { passkeys } = setup(t, path => {
    assert.equal(path, auth + '/options')
    return options
  })
  await assert.rejects(passkeys.login(), { name: 'NotAllowedError' })
})

test('logout waits for the sign-in response and suppresses a late login event', async t => {
  const events = []
  let finish
  let started
  const posting = new Promise(resolve => { started = resolve })
  const manager = setup(t, async path => {
    if (path === auth + '/options') return options
    if (path === auth) {
      started()
      return new Promise(resolve => { finish = resolve })
    }
    assert.equal(path, '/auth/logout')
    events.push('request logout')
  }, { get: async () => credential })
  manager.addEventListener(event => events.push(event.type))
  const pending = assert.rejects(manager.passkeys.login(), { name: 'AbortError' })
  await posting
  const logout = manager.logout()
  await new Promise(resolve => setImmediate(resolve))
  assert.deepEqual(events, [])
  finish({ clientId: 'test', authenticationMethod: 'passkey' })
  await Promise.all([pending, logout])
  assert.deepEqual(events, ['request logout', 'logout'])
})
