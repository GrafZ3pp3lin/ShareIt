import { argon2id } from 'hash-wasm';

/**
 * Argon2id cost for the package key: 19 MiB, two passes, one lane (the OWASP
 * Password Storage baseline). Client constants, not stored on the package: the
 * verifier must be derivable before the client may fetch anything. Measured at
 * ~50 ms on a desktop and ~330 ms at 6x CPU throttling (a mid-range phone);
 * 64 MiB / t=3 took ~1.6 s there, which is why the baseline won.
 */
const MEMORY_KIB = 19 * 1024;
const ITERATIONS = 2;
const PARALLELISM = 1;
const KEY_BYTES = 32;

/**
 * The raw Argon2id computation. It blocks its thread for the whole
 * derivation, so the app runs it in `argon2.worker.ts`; only tests (no
 * `Worker` in Node) call it directly. Imported lazily in both cases, so the
 * WASM is fetched only when a key is actually derived.
 */
export const computeArgon2id = async (
  passphrase: string,
  salt: Uint8Array<ArrayBuffer>
): Promise<Uint8Array<ArrayBuffer>> =>
  new Uint8Array(
    await argon2id({
      password: passphrase,
      salt,
      memorySize: MEMORY_KIB,
      iterations: ITERATIONS,
      parallelism: PARALLELISM,
      hashLength: KEY_BYTES,
      outputType: 'binary'
    })
  );
