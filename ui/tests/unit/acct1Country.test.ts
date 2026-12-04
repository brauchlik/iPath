// @vitest-environment jsdom
/// <reference types="vite/client" />
// eslint-disable-next-line @typescript-eslint/triple-slash-reference
/// <reference path="../../src/types/build.d.ts" />
import { afterEach, describe, expect, it } from 'vitest';
import { createApp, nextTick, ref, type App } from 'vue';
import { createI18n } from 'vue-i18n';
import en from '../../src/locales/en.json';
import de from '../../src/locales/de.json';
import { unflatten } from '../../src/i18n/locale';
import { COUNTRY_CODE_COUNT, countryOptions, displayCountry, pickCountry } from '../../src/account/countries';
import CountryField from '../../src/components/CountryField.vue';

describe('countries', () => {
  it('countryOptions_German_HasTheIsoListWithGermanNamesAndEnglishStoredNames', () => {
    const options = countryOptions('de');

    expect(options).toHaveLength(COUNTRY_CODE_COUNT);
    expect(COUNTRY_CODE_COUNT).toBe(249);
    expect(options.find((o) => o.code === 'CH')).toMatchObject({ name: 'Schweiz', english: 'Switzerland' });
    expect(options.find((o) => o.code === 'DE')).toMatchObject({ name: 'Deutschland', english: 'Germany' });
    expect(options.every((o) => o.name !== o.code && o.english !== o.code)).toBe(true);
  });

  it('countryOptions_TheCountriesEnginesNameDifferently_StoreOneFixedEnglishName_AndTheOtherSpellingsStillMatch', () => {
    const options = countryOptions('en');

    expect(options.find((o) => o.code === 'TR')?.english).toBe('Turkey');
    expect(options.find((o) => o.code === 'CZ')?.english).toBe('Czech Republic');
    expect(options.find((o) => o.code === 'MM')?.english).toBe('Myanmar');
    for (const [text, code] of [['Türkiye', 'TR'], ['Czechia', 'CZ'], ['Myanmar (Burma)', 'MM'], ['Burma', 'MM'], ['Czech Republic', 'CZ']] as const) {
      expect(pickCountry(text, options)?.code).toBe(code);
    }
  });

  it('displayCountry_KnownNameOrCode_ShowsTheNameInThePageLanguage_UnknownIsShownAsIs', () => {
    const options = countryOptions('de');

    expect(displayCountry('Switzerland', options)).toBe('Schweiz');
    expect(displayCountry('SWITZERLAND', options)).toBe('Schweiz');
    expect(displayCountry('CH', options)).toBe('Schweiz');
    expect(displayCountry('Schweiz', options)).toBe('Schweiz');
    expect(displayCountry('Helvetia (old)', options)).toBe('Helvetia (old)');
    expect(displayCountry('', options)).toBe('');
    expect(displayCountry(null, options)).toBe('');
  });

  it('pickCountry_NameInEitherLanguageOrCode_FindsIt_NonsenseFindsNothing', () => {
    const options = countryOptions('de');

    expect(pickCountry('schweiz', options)?.code).toBe('CH');
    expect(pickCountry('Switzerland', options)?.code).toBe('CH');
    expect(pickCountry('ch', options)?.code).toBe('CH');
    expect(pickCountry('Schwe', options)).toBeNull();
  });
});

const mounted: { app: App; root: HTMLElement }[] = [];
afterEach(() => {
  for (const { app, root } of mounted.splice(0)) {
    app.unmount();
    root.remove();
  }
  document.body.innerHTML = '';
});

async function render(stored: string | null, locale = 'de') {
  const root = document.createElement('div');
  document.body.append(root);
  const value = ref<string | null>(stored);
  const i18n = createI18n({ legacy: false, locale, messages: { en: unflatten(en), de: unflatten(de) } });
  const app = createApp({
    components: { CountryField },
    setup: () => ({ value }),
    template: '<CountryField id="c" v-model="value" label="Land" />',
  });
  app.use(i18n).mount(root);
  mounted.push({ app, root });
  await nextTick();
  const input = root.querySelector<HTMLInputElement>('#c')!;
  const typeAndLeave = async (text: string) => {
    input.value = text;
    input.dispatchEvent(new Event('input'));
    input.dispatchEvent(new Event('change'));
    await nextTick();
    await nextTick();
  };
  return { root, value, input, typeAndLeave };
}

describe('CountryField', () => {
  it('render_StoredEnglishName_ShowsThePageLanguageNameAndStoresNothing', async () => {
    const { value, input, root } = await render('Switzerland');

    expect(input.value).toBe('Schweiz');
    expect(value.value).toBe('Switzerland');
    expect(root.querySelectorAll('datalist option')).toHaveLength(249);
  });

  it('render_StoredCode_IsShownAsTheName_AndStaysACodeUntilAnotherCountryIsPicked', async () => {
    const { value, input, typeAndLeave } = await render('CH');
    expect(input.value).toBe('Schweiz');

    await typeAndLeave('Schweiz');
    expect(value.value).toBe('CH');

    await typeAndLeave('Deutschland');
    expect(value.value).toBe('Germany');
  });

  it('render_UnknownStoredValue_IsShown_AndKeptWhenTheTextIsNotAListedCountry', async () => {
    const { value, input, typeAndLeave } = await render('Helvetia (old)');
    expect(input.value).toBe('Helvetia (old)');

    await typeAndLeave('Schwe');

    expect(value.value).toBe('Helvetia (old)');
    expect(input.value).toBe('Helvetia (old)');
  });

  it('pick_InEnglishUi_StoresTheEnglishNameOfTheListedCountry', async () => {
    const { value, typeAndLeave } = await render(null, 'en');

    await typeAndLeave('Austria');

    expect(value.value).toBe('Austria');
  });

  it('clear_EmptyingTheField_StoresAnEmptyValue', async () => {
    const { value, typeAndLeave } = await render('Austria', 'en');

    await typeAndLeave('');

    expect(value.value).toBe('');
  });
});
