import { computeArgon2id } from './argon2.ts';

/** Request: `{ passphrase, salt }`. Response: `{ key }` or `{ error }`. One derivation per worker. */
export type Argon2Request = { passphrase: string; salt: Uint8Array<ArrayBuffer> };
export type Argon2Response = { key: Uint8Array<ArrayBuffer> } | { error: string };

// The app's tsconfig uses the DOM lib, so `self` is typed as Window; the
// options form of postMessage is the same in a dedicated worker.
const reply = (response: Argon2Response, transfer: Transferable[] = []) => self.postMessage(response, { transfer });

self.onmessage = async ({ data }: MessageEvent<Argon2Request>) => {
  try {
    const key = await computeArgon2id(data.passphrase, data.salt);
    reply({ key }, [key.buffer]);
  } catch (error) {
    reply({ error: error instanceof Error ? error.message : String(error) });
  }
};
