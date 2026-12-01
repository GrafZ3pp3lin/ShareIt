import type { User } from 'oidc-client-ts';
import { createContext, createSignal, onCleanup, onSettled, useContext } from 'solid-js';
import { getCurrentUser, getOidcSettings, getUserManager, isRejectedGrant } from '../../shared/auth/oidc.ts';

type AuthContextValue = {
  isEnabled: boolean;
  // Solid 2.0: a context value is snapshotted once by its provider, so reactive
  // state must be carried as accessors, not plain fields.
  isLoading: () => boolean;
  isAuthenticated: () => boolean;
  user: () => User | null;
  login: () => Promise<void> | void;
  logout: () => Promise<void> | void;
  handleCallback: () => Promise<void>;
};

const AuthContext = createContext<AuthContextValue>();

export function AuthProvider(props: { children: any }) {
  const settings = getOidcSettings();
  const [user, setUser] = createSignal<User | null>(null);
  const [isLoading, setIsLoading] = createSignal(Boolean(settings));
  const manager = getUserManager();

  const loadUser = async () => {
    if (!manager) {
      setIsLoading(false);
      return;
    }
    setIsLoading(true);
    try {
      setUser(await getCurrentUser());
    } catch {
      // Storage can be unavailable in restricted browsing modes.
      setUser(null);
    } finally {
      setIsLoading(false);
    }
  };

  if (manager) {
    const handleUserLoaded = (loadedUser: User) => {
      setUser(loadedUser);
    };
    const handleUserUnloaded = () => {
      setUser(null);
    };
    const handleSilentRenewError = (error: Error) => {
      // Only a rejected grant means the session is dead; a transient failure
      // (offline, timeout, authority 5xx) leaves the stored session usable for
      // the next load. removeUser raises userUnloaded, which resets the state.
      if (isRejectedGrant(error)) {
        void manager.removeUser().catch(() => undefined);
      }
    };
    manager.events.addUserLoaded(handleUserLoaded);
    manager.events.addUserUnloaded(handleUserUnloaded);
    manager.events.addSilentRenewError(handleSilentRenewError);
    onCleanup(() => {
      manager.events.removeUserLoaded(handleUserLoaded);
      manager.events.removeUserUnloaded(handleUserUnloaded);
      manager.events.removeSilentRenewError(handleSilentRenewError);
    });
  }
  onSettled(() => {
    void loadUser();
  });

  const logout = () => {
    // Access sessions are bearer grants held only for this tab. They must not
    // survive an explicit sign-out, even though the OIDC redirect happens next.
    try {
      sessionStorage.clear();
    } catch {
      // Storage can be unavailable in restricted browsing modes.
    }

    return manager ? manager.signoutRedirect() : undefined;
  };

  const value: AuthContextValue = {
    isEnabled: Boolean(settings),
    isLoading,
    isAuthenticated: () => Boolean(user()),
    user,
    login: () => (manager ? manager.signinRedirect() : undefined),
    logout,
    handleCallback: async () => {
      if (!manager) {
        return;
      }
      await manager.signinRedirectCallback();
      await loadUser();
    }
  };

  return <AuthContext value={value}>{props.children}</AuthContext>;
}

export function useAuth() {
  return useContext(AuthContext);
}
