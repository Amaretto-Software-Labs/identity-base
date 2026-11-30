const { test } = require('node:test')
const assert = require('node:assert/strict')
const { matchesUrlScope } = require('../dist')

test('URL scope matches an exact origin and complete path segments', () => {
  const base = 'https://example.test/api'
  assert.equal(matchesUrlScope('https://example.test/api/users', base), true)
  assert.equal(matchesUrlScope('https://example.test/apiary', base), false)
  assert.equal(matchesUrlScope('https://other.example.test/api/users', base), false)
  assert.equal(matchesUrlScope('/api/users', '/api', base), true)
})
