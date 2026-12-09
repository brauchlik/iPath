import { readdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { describe, expect, it } from 'vitest';

// SETSRC1: a password manager must not fill an admin secret or connection field (a Save would then override the server configuration).
// Every secret input of the admin area says autocomplete="new-password"; the connection fields say "off"; no id or name looks like a login field.
const root = join(__dirname, '..', '..', 'src');
const files = [
  ...readdirSync(join(root, 'admin')).filter((f) => f.endsWith('.vue')).map((f) => join(root, 'admin', f)),
  ...readdirSync(join(root, 'pages')).filter((f) => /^Admin.*\.vue$/.test(f)).map((f) => join(root, 'pages', f)),
];
// A tag ends at the first ">" outside a quoted attribute value (an arrow handler such as @input="(e) => ..." has one inside).
const tagsOf = (source: string) => source.match(/<(?:input|textarea)\b(?:[^>"']|"[^"]*"|'[^']*')*>/g) ?? [];

describe('Admin secret and connection fields', () => {
  it('SecretInputs_EveryPasswordInputAndTheKeyBoxes_AreNewPassword', () => {
    const secretTags: string[] = [];
    for (const file of files) {
      for (const tag of tagsOf(readFileSync(file, 'utf8'))) {
        if (/type="password"/.test(tag) || /data-testid="(storage-secret|push-key)"/.test(tag)) secretTags.push(tag);
      }
    }

    expect(secretTags.length).toBeGreaterThanOrEqual(5);
    for (const tag of secretTags) expect(tag).toMatch(/autocomplete="new-password"/);
  });

  it('ConnectionFields_MailSignInMailboxPushStorage_AreOff', () => {
    const wanted = ['mail-host', 'mail-port', 'mail-from-address', 'mail-user', 'mailimport-host', 'mailimport-user', 'push-project-id', 'storage-id'];
    const all = files.flatMap((file) => tagsOf(readFileSync(file, 'utf8')));
    for (const testid of wanted) {
      const tag = all.find((candidate) => candidate.includes(`data-testid="${testid}"`));
      expect(tag, testid).toBeDefined();
      expect(tag, testid).toMatch(/autocomplete="off"/);
    }
  });

  it('Ids_NoAdminFieldIsCalledLikeALogin', () => {
    for (const file of files) {
      for (const tag of tagsOf(readFileSync(file, 'utf8'))) {
        expect(tag, file).not.toMatch(/\b(?:id|name)="[^"]*(?:user|password|login)[^"]*"/i);
      }
    }
  });
});
