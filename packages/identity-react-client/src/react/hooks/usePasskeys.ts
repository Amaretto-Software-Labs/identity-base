import { useEffect, useState } from 'react'
import type { PasskeyConfiguration } from '../../core/types'
import { useIdentityContext } from '../IdentityProvider'

const disabled: PasskeyConfiguration = { enabled: false, maxPasskeysPerUser: 0 }

export function usePasskeys() {
  const { authManager } = useIdentityContext()
  const client = authManager.passkeys
  const [discovery, setDiscovery] = useState<{ client: typeof client; config: PasskeyConfiguration }>()

  useEffect(() => {
    let current = true
    client.configuration().then(
      config => { if (current) setDiscovery({ client, config }) },
      () => { if (current) setDiscovery({ client, config: disabled }) },
    )
    return () => { current = false }
  }, [client])

  return { client, ...(discovery?.client === client ? discovery.config : disabled) }
}
