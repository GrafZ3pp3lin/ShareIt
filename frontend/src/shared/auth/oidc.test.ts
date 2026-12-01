import { ErrorResponse } from 'oidc-client-ts';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

type Config = {
  authAuthority?: string;
  authClientId?: string;
  authRedirectUri?: string;
  authPostLogoutRedirectUri?: string;
  authScope?: string;
  authDpop: boolean;
};

const configState = vi.hoisted<{ current: Config }>(() => ({
  current: { authDpop: true }
}));

const oidcMock = vi.hoisted(() => {
  type FakeUser = { access_token: string; expired?: boolean; refresh_token?: string };

  const instances: FakeUserManager[] = [];

  class FakeUserManager {
    settings: Record<string, unknown>;
    events = {
      addUserLoaded: vi.fn(),
      removeUserLoaded: vi.fn(),
      addUserUnloaded: vi.fn(),
      removeUserUnloaded: vi.fn()
    };
    getUser = vi.fn<() => Promise<FakeUser | null>>(async () => null);
    signinSilent = vi.fn<() => Promise<FakeUser | null>>(async () => null);
    signinRedirect = vi.fn(async () => undefined);
    signoutRedirect = vi.fn(async () => undefined);
    signinRedirectCallback = vi.fn(async () => ({ access_token: 'callback-token' }));
    removeUser = vi.fn(async () => undefined);
    dpopProof = vi.fn<() => Promise<string | null>>(async () => null);

    constructor(settings: Record<string, unknown>) {
      this.settings = settings;
      instances.push(this);
    }
  }

  class FakeIndexedDbDPoPStore {
    readonly kind = 'indexeddb';
  }

  class FakeWebStorageStateStore {
    store: unknown;

    constructor(settings: { store: unknown }) {
      this.store = settings.store;
    }
  }

  class FakeInMemoryWebStorage {
    readonly kind = 'memory';
  }

  return {
    FakeUserManager,
    FakeIndexedDbDPoPStore,
    FakeWebStorageStateStore,
    FakeInMemoryWebStorage,
    instances
  };
});

vi.mock('oidc-client-ts', async (importOriginal) => {
  const actual = await importOriginal<typeof import('oidc-client-ts')>();

  return {
    ...actual,
    UserManager: oidcMock.FakeUserManager,
    IndexedDbDPoPStore: oidcMock.FakeIndexedDbDPoPStore,
    WebStorageStateStore: oidcMock.FakeWebStorageStateStore,
    InMemoryWebStorage: oidcMock.FakeInMemoryWebStorage
  };
});

vi.mock('../config/runtime-config.ts', () => ({
  getRuntimeConfig: () => configState.current
}));

const baseConfig: Config = {
  authAuthority: 'https://auth.example/realms/shareit',
  authClientId: 'shareit-spa',
  authScope: 'openid profile',
  authDpop: true
};

const loadOidc = async () => {
  vi.resetModules();
  return import('./oidc.ts');
};

describe('getOidcSettings', () => {
  beforeEach(() => {
    vi.resetModules();
    configState.current = { ...baseConfig };
    oidcMock.instances.length = 0;
    vi.stubGlobal('window', { location: { origin: 'https://app.example' } });
  });

  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('returns null when the authority or client id is missing', async () => {
    configState.current = { ...baseConfig, authAuthority: undefined };
    expect((await loadOidc()).getOidcSettings()).toBeNull();

    configState.current = { ...baseConfig, authClientId: '' };
    expect((await loadOidc()).getOidcSettings()).toBeNull();
  });

  it('builds the authorization-code settings with default redirect URIs', async () => {
    const { getOidcSettings } = await loadOidc();

    const settings = getOidcSettings();

    expect(settings).toMatchObject({
      authority: baseConfig.authAuthority,
      client_id: baseConfig.authClientId,
      scope: baseConfig.authScope,
      redirect_uri: 'https://app.example/auth/callback',
      post_logout_redirect_uri: 'https://app.example',
      response_type: 'code'
    });
    expect(settings?.dpop).toMatchObject({ bind_authorization_code: true });
    expect(settings?.dpop?.store).toBeInstanceOf(oidcMock.FakeIndexedDbDPoPStore);
  });

  it('uses configured redirect URIs and can disable DPoP', async () => {
    configState.current = {
      ...baseConfig,
      authRedirectUri: 'https://app.example/login/callback',
      authPostLogoutRedirectUri: 'https://app.example/goodbye',
      authDpop: false
    };

    const settings = (await loadOidc()).getOidcSettings();

    expect(settings?.redirect_uri).toBe('https://app.example/login/callback');
    expect(settings?.post_logout_redirect_uri).toBe('https://app.example/goodbye');
    expect(settings?.dpop).toBeUndefined();
  });

  it('persists the user in localStorage so a remembered session survives a browser restart', async () => {
    const localStorage = {};
    vi.stubGlobal('window', { location: { origin: 'https://app.example' }, localStorage });

    const settings = (await loadOidc()).getOidcSettings();

    expect(settings?.userStore).toEqual({ store: localStorage });
    expect(settings?.stateStore).toBe(settings?.userStore);
  });

  it('falls back to in-memory storage for the user and sign-in state when localStorage is unavailable', async () => {
    vi.stubGlobal('window', {
      location: { origin: 'https://app.example' },
      get localStorage(): Storage {
        throw new Error('access denied');
      }
    });

    const settings = (await loadOidc()).getOidcSettings();

    expect(settings?.userStore).toEqual({ store: expect.any(oidcMock.FakeInMemoryWebStorage) });
    expect(settings?.stateStore).toBe(settings?.userStore);
  });
});

describe('getUserManager', () => {
  beforeEach(() => {
    vi.resetModules();
    configState.current = { ...baseConfig };
    oidcMock.instances.length = 0;
    vi.stubGlobal('window', { location: { origin: 'https://app.example' } });
  });

  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('returns null and stays null when auth is not configured', async () => {
    configState.current = { ...baseConfig, authClientId: undefined };
    const { getUserManager } = await loadOidc();

    expect(getUserManager()).toBeNull();
    expect(getUserManager()).toBeNull();
    expect(oidcMock.instances).toHaveLength(0);
  });

  it('memoizes the manager singleton', async () => {
    const { getUserManager } = await loadOidc();

    const first = getUserManager();
    const second = getUserManager();

    expect(first).toBe(second);
    expect(oidcMock.instances).toHaveLength(1);
    expect(oidcMock.instances[0]).toBe(first);
  });
});

describe('getAuthToken', () => {
  beforeEach(() => {
    vi.resetModules();
    configState.current = { ...baseConfig };
    oidcMock.instances.length = 0;
    vi.stubGlobal('window', { location: { origin: 'https://app.example' } });
  });

  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('returns undefined when there is no manager', async () => {
    configState.current = { ...baseConfig, authAuthority: undefined };

    expect(await (await loadOidc()).getAuthToken()).toBeUndefined();
  });

  it('returns the stored user access token', async () => {
    const { getAuthToken, getUserManager } = await loadOidc();
    getUserManager();
    oidcMock.instances[0].getUser.mockResolvedValue({ access_token: 'access-token' });

    expect(await getAuthToken()).toBe('access-token');
  });
});

describe('getCurrentUser', () => {
  beforeEach(() => {
    vi.resetModules();
    configState.current = { ...baseConfig };
    oidcMock.instances.length = 0;
    vi.stubGlobal('window', { location: { origin: 'https://app.example' } });
  });

  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('returns null when there is no manager', async () => {
    configState.current = { ...baseConfig, authAuthority: undefined };

    expect(await (await loadOidc()).getCurrentUser()).toBeNull();
  });

  it('returns a live user without renewing', async () => {
    const { getCurrentUser, getUserManager } = await loadOidc();
    getUserManager();
    const manager = oidcMock.instances[0];
    manager.getUser.mockResolvedValue({ access_token: 'access-token', expired: false });

    expect(await getCurrentUser()).toEqual({ access_token: 'access-token', expired: false });
    expect(manager.signinSilent).not.toHaveBeenCalled();
  });

  it('renews an expired token with the refresh token', async () => {
    const { getCurrentUser, getUserManager } = await loadOidc();
    getUserManager();
    const manager = oidcMock.instances[0];
    manager.getUser.mockResolvedValue({
      access_token: 'expired-token',
      expired: true,
      refresh_token: 'refresh-token'
    });
    manager.signinSilent.mockResolvedValue({ access_token: 'renewed-token', expired: false });

    expect(await getCurrentUser()).toEqual({ access_token: 'renewed-token', expired: false });
    expect(manager.signinSilent).toHaveBeenCalledTimes(1);
    expect(manager.removeUser).not.toHaveBeenCalled();
  });

  it('drops the stored user when the refresh token is rejected', async () => {
    const { getCurrentUser, getUserManager } = await loadOidc();
    getUserManager();
    const manager = oidcMock.instances[0];
    manager.getUser.mockResolvedValue({
      access_token: 'expired-token',
      expired: true,
      refresh_token: 'refresh-token'
    });
    manager.signinSilent.mockRejectedValue(new ErrorResponse({ error: 'invalid_grant' }));

    expect(await getCurrentUser()).toBeNull();
    expect(manager.removeUser).toHaveBeenCalledTimes(1);
  });

  it('drops the stored user when renewal yields nothing', async () => {
    const { getCurrentUser, getUserManager } = await loadOidc();
    getUserManager();
    const manager = oidcMock.instances[0];
    manager.getUser.mockResolvedValue({
      access_token: 'expired-token',
      expired: true,
      refresh_token: 'refresh-token'
    });
    manager.signinSilent.mockResolvedValue(null);

    expect(await getCurrentUser()).toBeNull();
    expect(manager.removeUser).toHaveBeenCalledTimes(1);
  });

  it('keeps the stored user when renewal fails for a transient reason', async () => {
    const { getCurrentUser, getUserManager } = await loadOidc();
    getUserManager();
    const manager = oidcMock.instances[0];
    manager.getUser.mockResolvedValue({
      access_token: 'expired-token',
      expired: true,
      refresh_token: 'refresh-token'
    });
    manager.signinSilent.mockRejectedValue(new Error('network unreachable'));

    expect(await getCurrentUser()).toBeNull();
    expect(manager.removeUser).not.toHaveBeenCalled();
  });

  it('drops an expired user that has no refresh token', async () => {
    const { getCurrentUser, getUserManager } = await loadOidc();
    getUserManager();
    const manager = oidcMock.instances[0];
    manager.getUser.mockResolvedValue({ access_token: 'expired-token', expired: true });

    expect(await getCurrentUser()).toBeNull();
    expect(manager.signinSilent).not.toHaveBeenCalled();
    expect(manager.removeUser).toHaveBeenCalledTimes(1);
  });
});

describe('getDpopAuthHeaders', () => {
  beforeEach(() => {
    vi.resetModules();
    configState.current = { ...baseConfig };
    oidcMock.instances.length = 0;
    vi.stubGlobal('window', { location: { origin: 'https://app.example' } });
  });

  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('returns no headers when DPoP is disabled or there is no user', async () => {
    configState.current = { ...baseConfig, authDpop: false };
    const oidc = await loadOidc();
    oidc.getUserManager();

    expect(await oidc.getDpopAuthHeaders('https://api.example/items/1', 'GET')).toEqual({});
    expect(oidcMock.instances[0].dpopProof).not.toHaveBeenCalled();
  });

  it('returns no headers without an access token', async () => {
    const oidc = await loadOidc();
    oidc.getUserManager();
    oidcMock.instances[0].getUser.mockResolvedValue(null);

    expect(await oidc.getDpopAuthHeaders('https://api.example/items/1', 'GET')).toEqual({});
  });

  it('binds the proof to the URL and method', async () => {
    const oidc = await loadOidc();
    oidc.getUserManager();
    const manager = oidcMock.instances[0];
    manager.getUser.mockResolvedValue({ access_token: 'access-token' });
    manager.dpopProof.mockResolvedValue('proof-jwt');

    const headers = await oidc.getDpopAuthHeaders('https://api.example/items/1', 'POST');

    expect(headers).toEqual({ Authorization: 'DPoP access-token', DPoP: 'proof-jwt' });
    expect(manager.dpopProof).toHaveBeenCalledWith('https://api.example/items/1', expect.anything(), 'POST');
  });

  it('falls back to no headers when proof generation fails or returns nothing', async () => {
    const oidc = await loadOidc();
    oidc.getUserManager();
    const manager = oidcMock.instances[0];
    manager.getUser.mockResolvedValue({ access_token: 'access-token' });
    manager.dpopProof.mockResolvedValueOnce(null);
    manager.dpopProof.mockRejectedValueOnce(new Error('IndexedDB unavailable'));

    expect(await oidc.getDpopAuthHeaders('https://api.example/items/1', 'GET')).toEqual({});
    expect(await oidc.getDpopAuthHeaders('https://api.example/items/1', 'GET')).toEqual({});
  });
});
