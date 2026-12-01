import {
  ErrorResponse,
  IndexedDbDPoPStore,
  InMemoryWebStorage,
  UserManager,
  WebStorageStateStore,
  type User,
  type UserManagerSettings
} from 'oidc-client-ts';
import { getRuntimeConfig } from '../config/runtime-config.ts';

let manager: UserManager | null | undefined;

/**
 * Persists the signed-in user across browser restarts. Keycloak's "remember me"
 * lifetimes decide whether the stored refresh token still works on the next
 * visit; this store only decides whether the app can try. The library default
 * (sessionStorage) would sign the user out whenever the browser closes, which
 * makes a remembered session pointless.
 *
 * The same store also holds the in-flight sign-in state, so the fallback has to
 * cover both: a UserManager that is handed no store falls back to reading
 * localStorage/sessionStorage itself and throws while rendering. Restricted
 * browsing modes that deny storage therefore get in-memory storage instead.
 */
const createSettingsStore = (): WebStorageStateStore => {
  try {
    return new WebStorageStateStore({ store: window.localStorage });
  } catch {
    return new WebStorageStateStore({ store: new InMemoryWebStorage() });
  }
};

export const getOidcSettings = (): UserManagerSettings | null => {
  const config = getRuntimeConfig();
  if (!config.authAuthority || !config.authClientId) {
    return null;
  }

  const store = createSettingsStore();

  return {
    authority: config.authAuthority,
    client_id: config.authClientId,
    scope: config.authScope,
    redirect_uri: config.authRedirectUri ?? `${window.location.origin}/auth/callback`,
    post_logout_redirect_uri: config.authPostLogoutRedirectUri ?? window.location.origin,
    response_type: 'code',
    stateStore: store,
    userStore: store,
    // DPoP (RFC 9449): bind tokens to a non-extractable client key pair held in
    // IndexedDB. Requires the Keycloak client to require DPoP-bound tokens
    // (Keycloak >= 26.4) so the issued tokens carry `cnf.jkt`, which the API
    // then enforces via Auth:Dpop:Required.
    dpop: config.authDpop
      ? {
          bind_authorization_code: true,
          store: new IndexedDbDPoPStore()
        }
      : undefined
  };
};

export const getUserManager = () => {
  if (manager !== undefined) {
    return manager;
  }

  const settings = getOidcSettings();
  manager = settings ? new UserManager(settings) : null;
  return manager;
};

export const getAuthToken = async () => {
  const currentManager = getUserManager();
  if (!currentManager) {
    return undefined;
  }

  const user = await currentManager.getUser();
  return user?.access_token;
};

/**
 * True when a renewal failed because the authority rejected the grant itself
 * (`invalid_grant` from the token endpoint). Transient failures (offline,
 * timeout, authority 5xx) are not rejected grants: the stored session is still
 * usable, so it must survive them.
 */
export const isRejectedGrant = (error: unknown): error is ErrorResponse =>
  error instanceof ErrorResponse && error.error === 'invalid_grant';

/**
 * Loads the stored user, renewing an expired access token with the refresh
 * token before returning. `automaticSilentRenew` only renews while a token is
 * still live; a user restored from storage after the tab was closed or the
 * machine slept is already expired, and the library then cancels its expiring
 * timers instead of renewing. Renewing here keeps the restored session usable.
 *
 * Only a rejected grant drops the stored user (and its DPoP key) so the app
 * falls back to the signed-out state. A transient renewal failure keeps the
 * session for the next load instead of forcing a fresh sign-in.
 */
export const getCurrentUser = async (): Promise<User | null> => {
  const currentManager = getUserManager();
  if (!currentManager) {
    return null;
  }

  const user = await currentManager.getUser();
  if (!user || !user.expired) {
    return user;
  }

  // Without a refresh token there is nothing to renew with: signinSilent would
  // reach for the authorization endpoint, which this app does not configure.
  if (!user.refresh_token) {
    await currentManager.removeUser().catch(() => undefined);
    return null;
  }

  try {
    const renewed = await currentManager.signinSilent();
    if (renewed) {
      return renewed;
    }
  } catch (error) {
    if (!isRejectedGrant(error)) {
      return null;
    }
  }

  await currentManager.removeUser().catch(() => undefined);
  return null;
};

/**
 * Builds DPoP identity headers (`Authorization: DPoP` + one-time `DPoP` proof)
 * for an absolute request URL. Returns an empty object when DPoP is disabled,
 * no manager/user exists, or the proof could not be generated — callers fall
 * back to bearer headers in that case. The proof binds the exact URL (without
 * query/fragment, per RFC 9449) and HTTP method.
 */
export const getDpopAuthHeaders = async (url: string, httpMethod: string): Promise<Record<string, string>> => {
  const currentManager = getUserManager();
  if (!currentManager?.settings.dpop) {
    return {};
  }

  const user = await currentManager.getUser();
  if (!user?.access_token) {
    return {};
  }

  // Proof generation touches IndexedDB and WebCrypto; treat any failure as
  // "no proof available" so callers fall back to plain bearer headers.
  try {
    const proof = await currentManager.dpopProof(url, user, httpMethod);
    if (!proof) {
      return {};
    }

    return { Authorization: `DPoP ${user.access_token}`, DPoP: proof };
  } catch {
    return {};
  }
};
