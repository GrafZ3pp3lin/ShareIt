import { fireEvent, render, screen } from '@solidjs/testing-library';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { encode } from 'uqr';

import { I18nProvider } from '../../../i18n/i18n.tsx';
import { ResultPanel } from './result-panel.tsx';
import type { ComposerResult } from '../use-composer.ts';

vi.mock('uqr', { spy: true });
beforeEach(() => vi.clearAllMocks());

const PACKAGE_ID = '0192f3ab-7cde-7def-8abc-0123456789ab';
const LINK = `http://localhost:3001/s/${PACKAGE_ID}`;

const baseResult: ComposerResult = {
  link: LINK,
  expiryLabel: '7 days',
  accessesLabel: 'one access',
  passwordLabel: 'no password'
};

const renderPanel = (result: ComposerResult) => {
  const writeText = vi.fn(async () => undefined);
  Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });
  const onReset = vi.fn();
  render(() => (
    <I18nProvider>
      <ResultPanel result={result} onReset={onReset} />
    </I18nProvider>
  ));
  return { writeText, onReset };
};

const PLAIN_QR = 'QR code for the package link';
const COMBINED_QR = 'QR code for the link and passphrase';

const openQr = (name: string) => {
  const button = screen.getByRole('button', { name, expanded: false });
  fireEvent.click(button);
  return button;
};

describe('ResultPanel', () => {
  it('shows the UUID link and the no-password note for unprotected uploads', () => {
    renderPanel(baseResult);

    expect(screen.getByText('link ready')).toBeInTheDocument();
    expect(screen.getByText(LINK)).toBeInTheDocument();
    expect(screen.getByText(/Anyone with the link can open it/)).toBeInTheDocument();
    expect(screen.queryByText('passphrase')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: PLAIN_QR, expanded: false })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: COMBINED_QR })).not.toBeInTheDocument();
    expect(screen.getAllByRole('button', { name: 'copy' })).toHaveLength(1);
  });

  it('shows link, passphrase and combined link, and copies each one', async () => {
    const { writeText } = renderPanel({
      ...baseResult,
      passphrase: 'a b&c',
      passwordLabel: 'use generated password',
      linkWithPassphrase: `${LINK}#s=a%20b%26c`
    });

    expect(screen.getByText('a b&c')).toBeInTheDocument();
    expect(screen.getByText(`${LINK}#s=a%20b%26c`)).toBeInTheDocument();
    expect(screen.getByText(/different channels/)).toBeInTheDocument();
    expect(screen.getAllByRole('button', { name: 'copy' })).toHaveLength(3);

    fireEvent.click(screen.getAllByRole('button', { name: 'copy' })[2]);

    await screen.findAllByRole('button', { name: 'copied' });
    expect(writeText).toHaveBeenCalledWith(`${LINK}#s=a%20b%26c`);
  });

  it('generates the plain and combined QR codes independently on request', async () => {
    const linkWithPassphrase = `${LINK}#s=a%20b%26c`;
    renderPanel({ ...baseResult, linkWithPassphrase, passphrase: 'a b&c' });

    expect(encode).not.toHaveBeenCalled();
    expect(screen.queryByRole('img')).not.toBeInTheDocument();

    const plainButton = openQr(PLAIN_QR);
    expect(await screen.findByRole('img', { name: PLAIN_QR })).toBeInTheDocument();
    expect(encode).toHaveBeenCalledExactlyOnceWith(LINK, { border: 4 });
    expect(screen.queryByRole('img', { name: COMBINED_QR })).not.toBeInTheDocument();

    openQr(COMBINED_QR);
    expect(await screen.findByRole('img', { name: COMBINED_QR })).toBeInTheDocument();
    expect(encode).toHaveBeenNthCalledWith(2, linkWithPassphrase, { border: 4 });

    fireEvent.click(plainButton);
    expect(await screen.findByRole('button', { name: PLAIN_QR, expanded: false })).toBeInTheDocument();
    expect(screen.queryByRole('img', { name: PLAIN_QR })).not.toBeInTheDocument();
    expect(screen.getByRole('img', { name: COMBINED_QR })).toBeInTheDocument();
  });

  it('keeps the copy option if the link is too long to encode', async () => {
    const passphrase = 'a'.repeat(5000);
    renderPanel({ ...baseResult, passphrase, linkWithPassphrase: `${LINK}#s=${passphrase}` });
    openQr(COMBINED_QR);

    expect(await screen.findByText(/Could not generate a QR code/)).toBeInTheDocument();
    expect(screen.queryByRole('img')).not.toBeInTheDocument();
    expect(screen.getAllByRole('button', { name: 'copy' })).toHaveLength(3);
  });

  it('puts the formatted code first and hides the link and password in code mode', () => {
    renderPanel({
      ...baseResult,
      code: 'ABC234',
      expiryLabel: '10 minutes',
      passwordLabel: 'use a code'
    });

    expect(screen.getByText('ABC-234')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /QR code/ })).not.toBeInTheDocument();
    expect(screen.queryByText(LINK)).not.toBeInTheDocument();
    expect(screen.queryByText('passphrase')).not.toBeInTheDocument();
    expect(screen.queryByText(/Anyone with the link can open it/)).not.toBeInTheDocument();
    expect(screen.getByText(/Single use, valid for 10 minutes/)).toBeInTheDocument();
    expect(screen.getAllByRole('button', { name: 'copy' })).toHaveLength(1);
  });

  it('resets the form', () => {
    const { onReset } = renderPanel(baseResult);

    fireEvent.click(screen.getByRole('button', { name: 'Upload another' }));
    expect(onReset).toHaveBeenCalledTimes(1);
  });
});
