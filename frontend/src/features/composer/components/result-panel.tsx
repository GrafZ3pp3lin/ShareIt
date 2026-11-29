import { Show } from 'solid-js';
import { useI18n } from '../../../i18n/i18n.tsx';
import { CopyButton } from '../../../shared/components/copy-button.tsx';
import { formatShortCode } from '../../../shared/short-code.ts';
import type { ComposerResult } from '../use-composer.ts';

type ResultPanelProps = {
  result: ComposerResult;
  onReset: () => void;
};

export function ResultPanel(props: ResultPanelProps) {
  const { t } = useI18n();

  const isCodeMode = () => Boolean(props.result.code);

  const summary = () =>
    t('result.summary', {
      expiry: props.result.expiryLabel,
      downloads: props.result.accessesLabel,
      password: props.result.passwordLabel
    });

  return (
    <div class="grid w-full gap-4">
      <div class="flex flex-wrap items-center justify-between gap-2">
        <span class="tiny-label text-ink">{t('result.ready')}</span>
        <span class="font-mono text-xs text-muted">{summary()}</span>
      </div>

      <Show when={props.result.code}>
        {(code) => (
          <>
            <div class="caution">
              <b class="text-ink">{t('result.codeSelfOpenTitle')}</b> {t('result.codeSelfOpenBody')}
            </div>

            <div class="grid gap-1.5">
              <div class="tiny-label">{t('result.code')}</div>
              <div class="link-field">
                <span class="min-w-0 flex-1 truncate font-mono text-2xl tracking-[0.08em] text-ink">
                  {formatShortCode(code())}
                </span>
                <CopyButton value={formatShortCode(code())} variant="inline" />
              </div>
              <p class="text-xs text-muted">{t('result.codeNote')}</p>
            </div>
          </>
        )}
      </Show>

      <Show when={!isCodeMode()}>
        <div class="caution">
          <b class="text-ink">{t('result.selfOpenTitle')}</b> {t('result.selfOpenBody')}
        </div>

        <div class="grid gap-1.5">
          <div class="tiny-label">{t('result.link')}</div>
          <div class="link-field">
            <span class="min-w-0 flex-1 truncate">{props.result.link}</span>
            <CopyButton value={props.result.link} variant="inline" />
          </div>
        </div>

        <Show when={props.result.passphrase}>
          {(passphrase) => (
            <>
              <div class="grid gap-1.5">
                <div class="tiny-label">{t('result.passphrase')}</div>
                <div class="link-field">
                  <span class="min-w-0 flex-1 break-all">{passphrase()}</span>
                  <CopyButton value={passphrase()} variant="inline" />
                </div>
              </div>

              <div class="grid gap-1.5">
                <div class="tiny-label">{t('result.combined')}</div>
                <div class="link-field">
                  <span class="min-w-0 flex-1 truncate">{props.result.linkWithPassphrase}</span>
                  <CopyButton value={props.result.linkWithPassphrase ?? ''} variant="inline" />
                </div>
                <div class="caution">{t('result.channels')}</div>
              </div>
            </>
          )}
        </Show>

        <Show when={!props.result.passphrase}>
          <div class="caution">{t('result.noPasswordNote')}</div>
        </Show>
      </Show>

      <button type="button" class="btn btn-secondary w-fit" onClick={props.onReset}>
        {t('result.another')}
      </button>
    </div>
  );
}
