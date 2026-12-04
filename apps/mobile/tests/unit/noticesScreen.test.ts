import { describe, expect, it } from 'vitest';
import { createSSRApp, h } from 'vue';
import { renderToString } from 'vue/server-renderer';
import { createI18n } from 'vue-i18n';
import NoticesScreen from '../../src/screens/NoticesScreen.vue';
import de from '../../src/locales/de.json';
import en from '../../src/locales/en.json';
import fr from '../../src/locales/fr.json';

// APPLIC: the "Open-source licences" screen shows THIRD-PARTY-NOTICES.md, bundled at build time, so SQLCipher's name and licence reach a place the user can open.
async function render(locale: 'en' | 'de' | 'fr'): Promise<string> {
  const i18n = createI18n({ legacy: false, locale, messages: { en, de, fr } });
  const app = createSSRApp({ render: () => h(NoticesScreen) });
  app.use(i18n);
  return renderToString(app);
}

describe('the open-source licences screen', () => {
  it('notices_Screen_ShowsTheTitleAndTheBundledText_WithSqlCipherAndItsLicence', async () => {
    const html = await render('en');

    expect(html).toContain('data-testid="notices-screen"');
    expect(html).toContain('Open-source licences');
    expect(html).toContain('data-testid="notices-text"');
    expect(html).toContain('SQLCipher');
    expect(html).toContain('ZETETIC LLC');
  });

  it('notices_Screen_TitleExistsInEveryLanguage', async () => {
    expect(await render('de')).toContain('Open-Source-Lizenzen');
    expect(await render('fr')).toContain('Licences open source');
  });
});
