import { useCallback, useEffect, useRef, useState } from 'react'
import { usePasskeys } from './usePasskeys'

export function usePasskeyLogin() {
  const { enabled, client } = usePasskeys()
  const [isLoading, setLoading] = useState(false)
  const [error, setError] = useState<unknown>(null)

  const prompting = useRef(false)
  useEffect(() => () => {
    if (prompting.current) void client.cancel()
  }, [client])

  const login = useCallback(async () => {
    prompting.current = true
    setLoading(true)
    setError(null)
    try {
      return await client.login()
    } catch (reason) {
      setError(reason)
      throw reason
    } finally {
      prompting.current = false
      setLoading(false)
    }
  }, [client])

  return { enabled, isLoading, error, login }
}
