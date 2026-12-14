import type { Argon2Request, Argon2Response } from './argon2.worker.ts';
import { toBase64Url } from './base64url.ts';
import { concatBytes, toArrayBuffer, utf8 } from './bytes.ts';
import { idBytes, normalizeId } from './ids.ts';

/**
 * The 32-byte Argon2id output (parameters in `argon2.ts`). It is used as an HMAC key (verifier) and as the
 * HKDF input for the per-item content and metadata keys.
 */
export type PackageKey = Uint8Array<ArrayBuffer>;

/**
 * `SHA-256("shareit/salt:" || packageId bytes)`. A salt is not a secret; it is
 * derived from the link so the client can derive the verifier before it has
 * fetched anything.
 */
export const packageSalt = async (packageId: string): Promise<Uint8Array<ArrayBuffer>> => {
  const material = concatBytes(utf8('shareit/salt:'), idBytes(packageId));
  return new Uint8Array(await crypto.subtle.digest('SHA-256', toArrayBuffer(material)));
};

/**
 * Derives the package key with Argon2id. In the browser the work runs in a
 * dedicated worker, so the page stays responsive during the derivation; Node
 * (the unit and component tests) has no `Worker` and computes it inline.
 */
export const deriveKeyBits = async (passphrase: string, salt: Uint8Array<ArrayBuffer>): Promise<PackageKey> => {
  if (typeof Worker === 'undefined') {
    const { computeArgon2id } = await import('./argon2.ts');
    return computeArgon2id(passphrase, salt);
  }
  return deriveInWorker({ passphrase, salt });
};

const deriveInWorker = (request: Argon2Request): Promise<PackageKey> =>
  new Promise((resolve, reject) => {
    const worker = new Worker(new URL('./argon2.worker.ts', import.meta.url), { type: 'module' });
    const finish = (settle: () => void) => {
      worker.terminate();
      settle();
    };
    worker.onmessage = ({ data }: MessageEvent<Argon2Response>) =>
      finish(() => ('key' in data ? resolve(data.key) : reject(new Error(`Key derivation failed: ${data.error}`))));
    worker.onerror = (event) => {
      event.preventDefault();
      finish(() => reject(new Error(`Key derivation worker failed: ${event.message}`)));
    };
    worker.postMessage(request);
  });

const deriveSubkey = async (key: PackageKey, itemId: string, info: string): Promise<CryptoKey> => {
  const hkdf = await crypto.subtle.importKey('raw', toArrayBuffer(key), 'HKDF', false, ['deriveKey']);
  return crypto.subtle.deriveKey(
    {
      name: 'HKDF',
      hash: 'SHA-256',
      salt: toArrayBuffer(idBytes(itemId)),
      info: toArrayBuffer(utf8(info))
    },
    hkdf,
    { name: 'AES-GCM', length: 256 },
    false,
    ['encrypt', 'decrypt']
  );
};

/**
 * Per-item content key. The salt is the item id, the label keeps content and
 * metadata key domains separate.
 */
export const itemKey = (key: PackageKey, itemId: string): Promise<CryptoKey> =>
  deriveSubkey(key, itemId, 'shareit/item');

/**
 * Per-item metadata key (names and MIME types).
 */
export const metaKey = (key: PackageKey, itemId: string): Promise<CryptoKey> =>
  deriveSubkey(key, itemId, 'shareit/item-meta');

/**
 * The value stored on the package and sent back in `X-Unlock-Proof`. It is a
 * bearer proof of the passphrase — treated like a secret by the server.
 */
export const unlockProof = async (key: PackageKey, packageId: string): Promise<string> => {
  const hmac = await crypto.subtle.importKey('raw', toArrayBuffer(key), { name: 'HMAC', hash: 'SHA-256' }, false, [
    'sign'
  ]);
  const mac = await crypto.subtle.sign(
    'HMAC',
    hmac,
    toArrayBuffer(concatBytes(utf8('shareit/unlock:'), utf8(normalizeId(packageId))))
  );
  return toBase64Url(new Uint8Array(mac));
};

/**
 * Binds a frame to its package, item, role, chunk index and final flag. Ids
 * are normalized in one place, shared with key derivation.
 */
export type FrameRole = 'item' | 'meta';

export const frameAad = (
  packageId: string,
  itemId: string,
  role: FrameRole,
  chunkIndex: number,
  isFinal: boolean
): Uint8Array<ArrayBuffer> =>
  utf8(`shareit/frame:1:${normalizeId(packageId)}:${normalizeId(itemId)}:${role}:${chunkIndex}:${isFinal ? 1 : 0}`);
