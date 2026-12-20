export type { IdentityAngularClientConfig, IdentityTokenAttachmentRule } from './public-types'

export { IDENTITY_CLIENT_CONFIG, IDENTITY_AUTH_MANAGER } from './tokens'
export { provideIdentityClient } from './providers'

export { IdentityAuthService } from './services/IdentityAuthService'
export { IdentityAdminService } from './services/IdentityAdminService'
export { IdentityAuthInterceptor } from './http/IdentityAuthInterceptor'
export { IdentityRequireAuthGuard } from './guards/IdentityRequireAuthGuard'

export { IdentityPasskeyService } from './services/IdentityPasskeyService'
export type { PasskeyConfiguration, PasskeyLoginResponse, PasskeySummary } from '@identity-base/client-core'
