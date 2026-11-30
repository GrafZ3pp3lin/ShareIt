type UmamiPayload = {
  url?: string;
  [key: string]: unknown;
};

type UmamiTracker = {
  track: (payload: UmamiPayload | ((props: UmamiPayload) => UmamiPayload)) => void;
};

declare global {
  interface Window {
    umami?: UmamiTracker;
  }
}

/**
 * Records one manual pageview for the given pathname. The payload callback
 * replaces umami's automatic URL, which would otherwise contain the full
 * location. Share routes are never tracked because the package id is a
 * capability.
 */
export const trackPageView = (pathname: string): void => {
  if (pathname.startsWith('/s/')) {
    return;
  }

  window.umami?.track((props) => ({ ...props, url: pathname }));
};
