import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { trackPageView } from './analytics.ts';

const track = vi.fn();

describe('trackPageView', () => {
  beforeEach(() => {
    track.mockReset();
    vi.stubGlobal('window', { umami: { track } });
  });

  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('tracks the app and legal routes', () => {
    for (const pathname of ['/', '/links', '/imprint', '/privacy']) {
      trackPageView(pathname);
    }

    expect(track).toHaveBeenCalledTimes(4);
  });

  it('never tracks share links', () => {
    trackPageView('/s/0192f3a0-1111-7000-8000-000000000000');

    expect(track).not.toHaveBeenCalled();
  });

  it('sends only the bare pathname', () => {
    trackPageView('/links');

    const payload = track.mock.calls[0]?.[0];
    if (typeof payload !== 'function') {
      throw new Error('Expected a manual pageview payload callback.');
    }

    expect(payload({ url: 'https://shareit.kroet.de/links?secret=1#fragment' })).toEqual({ url: '/links' });
  });

  it('does nothing when the tracker has not loaded yet', () => {
    vi.stubGlobal('window', {});

    expect(() => trackPageView('/')).not.toThrow();
  });
});
