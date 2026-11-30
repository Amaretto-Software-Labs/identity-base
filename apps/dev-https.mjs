import { execFileSync } from 'node:child_process'
import { mkdtempSync, readFileSync, rmSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'

export function developmentHttps() {
  const { SAMPLE_HTTPS_CERT, SAMPLE_HTTPS_KEY } = process.env
  if (SAMPLE_HTTPS_CERT || SAMPLE_HTTPS_KEY) {
    if (!SAMPLE_HTTPS_CERT || !SAMPLE_HTTPS_KEY) {
      throw new Error('Set both SAMPLE_HTTPS_CERT and SAMPLE_HTTPS_KEY to local PEM files.')
    }
    return { cert: readFileSync(SAMPLE_HTTPS_CERT), key: readFileSync(SAMPLE_HTTPS_KEY) }
  }

  const directory = mkdtempSync(join(tmpdir(), 'identity-sample-https-'))
  const certificate = join(directory, 'localhost.pem')
  try {
    execFileSync('dotnet', ['dev-certs', 'https', '--export-path', certificate, '--format', 'PEM', '--no-password'])
    return { cert: readFileSync(certificate), key: readFileSync(join(directory, 'localhost.key')) }
  } finally {
    rmSync(directory, { recursive: true, force: true })
  }
}
