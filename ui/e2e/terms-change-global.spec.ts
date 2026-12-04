// E2E1: the specs that change system-wide state run here, in one file (so one after the other: the read-only mode of one would answer
// 503 to the member writes of the next) and in the project that runs alone after the others (playwright.config.ts matches the file name).
// Mail pause and mail settings (e1), read-only mode, languages and contact (s1), the front page and news (ct1), the community's General form (w1: the wizard of every group of the community gets a Questionnaire page while it is linked), then the published terms (the former terms-change.spec.ts: a new version breaks every registration after it).
import './global-state/e1';
import './global-state/s1';
import './global-state/ct1';
import './global-state/w1';
import './global-state/terms';
