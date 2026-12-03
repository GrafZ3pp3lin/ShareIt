import { For, Show } from 'solid-js';
import IconChevronDown from '~icons/lucide/chevron-down';
import IconClock from '~icons/lucide/clock';
import IconEye from '~icons/lucide/eye';
import { useI18n } from '../../../i18n/i18n.tsx';
import { ACCESS_COUNT_OPTIONS, EXPIRY_OPTIONS } from '../composer-options.ts';

type CommitBarProps = {
  /** Signed-in users outside code mode pick expiry and accesses; everyone else sees fixed limits. */
  canPickLimits: boolean;
  expiryIndex: number;
  accessIndex: number;
  fixedLimitsLabel: string;
  submitLabel: string;
  canSubmit: boolean;
  onExpiryChange: (index: number) => void;
  onDownloadsChange: (index: number) => void;
  onCancel: () => void;
  showCancel: boolean;
};

/**
 * Sticky bottom bar: the link limits as pills on the left, the primary action
 * on the right. The pills are native selects, so a phone opens its own picker.
 */
export function CommitBar(props: CommitBarProps) {
  const { t } = useI18n();

  const downloadLabel = (count: number | null) => {
    if (count == null) {
      return t('options.downloads.unlimited');
    }
    return count === 1 ? t('options.downloads.once') : t('options.downloads.count', { count });
  };

  return (
    <div class="commit-bar">
      <div class="flex flex-wrap items-center gap-1.5">
        <Show
          when={props.canPickLimits}
          fallback={
            <span class="option-pill border-dashed text-muted">
              <IconClock class="h-3.5 w-3.5" aria-hidden="true" />
              {props.fixedLimitsLabel}
            </span>
          }
        >
          <label class="option-pill">
            <IconClock class="h-3.5 w-3.5 shrink-0" aria-hidden="true" />
            <select
              class="option-pill-select"
              aria-label={t('options.expiry.label')}
              onChange={(event) => props.onExpiryChange(Number(event.currentTarget.value))}
            >
              <For each={EXPIRY_OPTIONS}>
                {(option, index) => (
                  <option value={index()} selected={index() === props.expiryIndex}>
                    {t(option.labelKey)}
                  </option>
                )}
              </For>
            </select>
            <IconChevronDown class="pointer-events-none absolute right-2.5 h-3 w-3 text-muted" aria-hidden="true" />
          </label>

          <label class="option-pill">
            <IconEye class="h-3.5 w-3.5 shrink-0" aria-hidden="true" />
            <select
              class="option-pill-select"
              aria-label={t('options.downloads.label')}
              onChange={(event) => props.onDownloadsChange(Number(event.currentTarget.value))}
            >
              <For each={ACCESS_COUNT_OPTIONS}>
                {(count, index) => (
                  <option value={index()} selected={index() === props.accessIndex}>
                    {downloadLabel(count)}
                  </option>
                )}
              </For>
            </select>
            <IconChevronDown class="pointer-events-none absolute right-2.5 h-3 w-3 text-muted" aria-hidden="true" />
          </label>
        </Show>
      </div>

      <div class="flex w-full items-center gap-3 sm:w-auto">
        {props.showCancel ? (
          <button
            type="button"
            class="cursor-pointer font-mono text-xs text-muted underline transition hover:text-ink"
            onClick={props.onCancel}
          >
            {t('composer.cancel')}
          </button>
        ) : null}
        <button type="submit" class="btn btn-primary flex-1 sm:flex-none" disabled={!props.canSubmit}>
          {props.submitLabel}
        </button>
      </div>
    </div>
  );
}
