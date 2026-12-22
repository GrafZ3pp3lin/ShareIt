import { Show, createSignal, createUniqueId } from 'solid-js';
import IconQrCode from '~icons/lucide/qr-code';
import { useI18n } from '../../../i18n/i18n.tsx';
import { CopyButton } from '../../../shared/components/copy-button.tsx';

export function ShareLinkRow(props: { link: string; includesPassphrase?: boolean }) {
  const { t } = useI18n();
  const panelId = createUniqueId();
  const [open, setOpen] = createSignal(false);
  const [qr, setQr] = createSignal<{ size: number; path: string }>();
  const [loading, setLoading] = createSignal(false);
  const [failed, setFailed] = createSignal(false);
  const label = () => t(props.includesPassphrase ? 'result.combinedQrLabel' : 'result.qrLabel');

  const generate = async () => {
    if (qr() || loading()) {
      return;
    }

    setLoading(true);
    setFailed(false);
    try {
      const { encode } = await import('uqr');
      const { size, data } = encode(props.link, { border: 4 });
      const modules = data.flatMap((row, y) => row.flatMap((dark, x) => (dark ? [`M${x} ${y}h1v1h-1z`] : [])));
      setQr({ size, path: modules.join('') });
    } catch {
      setFailed(true);
    } finally {
      setLoading(false);
    }
  };

  return (
    <>
      <div class="link-field">
        <span class="min-w-0 flex-1 truncate">{props.link}</span>
        <button
          type="button"
          class="inline-flex min-h-6 shrink-0 items-center gap-1 rounded px-1 text-[11px] font-semibold text-ink hover:text-brand focus-visible:outline-2 focus-visible:outline-brand aria-expanded:bg-panel aria-expanded:text-brand"
          aria-label={label()}
          aria-expanded={open() ? 'true' : 'false'}
          aria-controls={panelId}
          onClick={() => {
            const next = !open();
            setOpen(next);
            if (next) {
              void generate();
            }
          }}
        >
          <IconQrCode class="size-3.5" aria-hidden="true" />
          {t('result.qr')}
        </button>
        <CopyButton value={props.link} variant="inline" />
      </div>
      <div id={panelId} hidden={!open()}>
        <div class="grid justify-items-center gap-2 rounded-lg border border-border-soft bg-panel-soft p-3 text-center">
          <p class="note empty:sr-only" role="status">
            {loading() ? t('result.loadingQr') : failed() ? t('result.failedQr') : ''}
          </p>
          <Show when={qr()}>
            {(image) => (
              <>
                <svg
                  role="img"
                  aria-label={label()}
                  class="aspect-square w-64 max-w-full rounded-lg border border-border-soft"
                  viewBox={`0 0 ${image().size} ${image().size}`}
                  shape-rendering="crispEdges"
                >
                  <rect width={image().size} height={image().size} fill="white" />
                  <path d={image().path} fill="black" />
                </svg>
                <p class="note max-w-sm">{t(props.includesPassphrase ? 'result.combinedQrHint' : 'result.qrHint')}</p>
              </>
            )}
          </Show>
        </div>
      </div>
    </>
  );
}
