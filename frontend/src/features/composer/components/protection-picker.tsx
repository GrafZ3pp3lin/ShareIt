import { clsx } from 'clsx/lite';
import { For, Show, createSignal, onSettled } from 'solid-js';
import { useI18n } from '../../../i18n/i18n.tsx';
import type { PassphraseStrength } from '../../../shared/crypto/passphrase.ts';
import type { PasswordMode } from '../use-composer.ts';

type ProtectionPickerProps = {
  mode: PasswordMode;
  customPassphrase: string;
  customError: string | null;
  strength: PassphraseStrength;
  onModeChange: (mode: PasswordMode) => void;
  onCustomInput: (value: string) => void;
};

const MODES = ['generate', 'custom', 'off', 'code'] as const satisfies readonly PasswordMode[];

const CHOICE_KEYS = {
  generate: 'options.password.choice.generate',
  custom: 'options.password.choice.custom',
  off: 'options.password.choice.off',
  code: 'options.password.choice.code'
} as const satisfies Record<PasswordMode, string>;

const DESCRIPTION_KEYS = {
  generate: 'options.password.description.generate',
  custom: 'options.password.description.custom',
  off: 'options.password.description.off',
  code: 'options.password.description.code'
} as const satisfies Record<PasswordMode, string>;

/**
 * How the package is protected, as an always-visible radio list. Only the
 * selected row shows its description; the own-password input opens inside its
 * row, indented to the label text (radio width + gap), and takes focus so a
 * custom password is one tap and then typing.
 */
export function ProtectionPicker(props: ProtectionPickerProps) {
  const { t } = useI18n();
  const [revealed, setRevealed] = createSignal(false);
  let fieldset: HTMLFieldSetElement | undefined;

  onSettled(() => {
    // The browser can restore native checked state independently of the composer.
    const syncChecked = () => {
      const radio = fieldset?.querySelector<HTMLInputElement>(`input[type="radio"][value="${props.mode}"]`);
      if (radio && !radio.checked) {
        radio.checked = true;
      }
    };
    const syncOnVisible = () => {
      if (document.visibilityState === 'visible') {
        syncChecked();
      }
    };
    window.addEventListener('pageshow', syncChecked);
    document.addEventListener('visibilitychange', syncOnVisible);
    return () => {
      window.removeEventListener('pageshow', syncChecked);
      document.removeEventListener('visibilitychange', syncOnVisible);
    };
  });

  const strengthLabel = () => {
    const strength = props.strength;
    if (strength <= 1) {
      return t('options.password.strength.weak');
    }
    return strength === 2 ? t('options.password.strength.ok') : t('options.password.strength.strong');
  };

  return (
    <fieldset
      ref={(element) => {
        fieldset = element;
      }}
      class="m-0 grid gap-px rounded-xl border border-border-soft bg-panel p-1.5"
    >
      <legend class="sr-only">{t('options.password.label')}</legend>
      <For each={MODES}>
        {(mode) => {
          const selected = () => props.mode === mode;
          const descriptionId = `protection-${mode}-description`;

          return (
            <div class={clsx('grid gap-1 rounded-lg px-2.5 py-2', selected() && 'bg-panel-soft')}>
              <label class="flex cursor-pointer items-center gap-2.5 text-sm text-ink">
                <input
                  type="radio"
                  name="password-mode"
                  value={mode}
                  class="m-0 h-4 w-4 shrink-0 cursor-pointer accent-ink"
                  checked={selected()}
                  aria-describedby={selected() ? descriptionId : undefined}
                  onChange={() => props.onModeChange(mode)}
                />
                {t(CHOICE_KEYS[mode])}
              </label>

              <Show when={selected()}>
                <div class="ml-6.5 grid gap-2">
                  <p id={descriptionId} class="note">
                    {t(DESCRIPTION_KEYS[mode])}
                  </p>

                  <Show when={mode === 'custom'}>
                    <div class="flex items-center gap-2 rounded-lg border border-border-soft bg-panel px-3 py-2">
                      <input
                        ref={(element) => queueMicrotask(() => element.focus())}
                        type={revealed() ? 'text' : 'password'}
                        class="min-w-0 flex-1 bg-transparent font-mono text-xs text-ink outline-none"
                        value={props.customPassphrase}
                        aria-label={t('options.password.customLabel')}
                        aria-invalid={props.customError ? 'true' : undefined}
                        placeholder={t('options.password.customPlaceholder')}
                        autocomplete="new-password"
                        onInput={(event) => props.onCustomInput(event.currentTarget.value)}
                      />
                      <button
                        type="button"
                        class="cursor-pointer font-mono text-[11px] text-muted transition hover:text-ink"
                        onClick={() => setRevealed((value) => !value)}
                      >
                        {revealed() ? t('options.password.hide') : t('options.password.show')}
                      </button>
                    </div>

                    <div class="flex flex-wrap items-center justify-between gap-2 font-mono text-[11px] text-muted">
                      <span class="flex items-center gap-1">
                        <For each={[1, 2, 3]}>
                          {(level) => (
                            <i
                              class={clsx(
                                'h-1 w-4 rounded-sm',
                                props.customError === null && props.strength >= level ? 'bg-ink' : 'bg-border-soft'
                              )}
                            />
                          )}
                        </For>
                        <span class="ml-1">
                          {props.customError === null && props.customPassphrase.length > 0 ? strengthLabel() : ''}
                        </span>
                      </span>
                      <span>{t('options.password.suggestion')}</span>
                    </div>

                    <Show when={props.customError}>
                      <p class="font-mono text-[11px] text-ink">{props.customError}</p>
                    </Show>
                  </Show>
                </div>
              </Show>
            </div>
          );
        }}
      </For>
    </fieldset>
  );
}
