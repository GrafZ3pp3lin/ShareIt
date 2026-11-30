import { toBase64Url } from './base64url.ts';

const PASSPHRASE_MIN_LENGTH = 16;

/**
 * 32 random bytes as URL-safe base64 (43 chars). The wider input keeps a
 * 128-bit margin against Grover's quadratic speedup; shown once on the result
 * screen, and a custom passphrase can be used instead.
 */
export const generatePassphrase = (): string => toBase64Url(crypto.getRandomValues(new Uint8Array(32)));

export type PassphraseStrength = 0 | 1 | 2 | 3;

export type PassphraseCheck = {
  valid: boolean;
  strength: PassphraseStrength;
};

/**
 * Minimum 16 characters plus a rough strength hint for the custom field.
 * The server never sees the value, so this is a UX guard only.
 */
export const validatePassphrase = (value: string): PassphraseCheck => {
  const trimmed = value.trim();
  if (trimmed.length < PASSPHRASE_MIN_LENGTH) {
    return { valid: false, strength: 0 };
  }

  const characterClasses = [/[a-z]/, /[A-Z]/, /\d/, /[^a-zA-Z0-9]/].filter((pattern) => pattern.test(trimmed)).length;

  // The length bonus must sit above the minimum or every valid passphrase
  // would start at "ok" and the "weak" label could never be reached.
  const score = 1 + (trimmed.length >= 20 ? 1 : 0) + (characterClasses >= 2 ? 1 : 0);
  return { valid: true, strength: toStrength(score) };
};

const toStrength = (score: number): PassphraseStrength => {
  if (score >= 3) {
    return 3;
  }
  return score === 2 ? 2 : 1;
};
