import { describe, expect, it } from 'vitest';
import { resolveBuildCommit } from '../../buildCommit';

const gitSays = (text: string) => () => text;
const noGit = () => {
  throw new Error('git is not available');
};

describe('resolveBuildCommit', () => {
  it('resolveBuildCommit_EnvironmentWins_OverGit', () => {
    expect(resolveBuildCommit('63f884f1', gitSays('deadbee\n'))).toBe('63f884f1');
  });

  it('resolveBuildCommit_DirtyMarkFromTheBuildScript_IsKept', () => {
    expect(resolveBuildCommit('63f884f1-dirty', noGit)).toBe('63f884f1-dirty');
  });

  it.each([undefined, '', '  '])('resolveBuildCommit_NoEnvironment_%j_UsesGit', (value) => {
    expect(resolveBuildCommit(value, gitSays('deadbee\n'))).toBe('deadbee');
  });

  it('resolveBuildCommit_NeitherEnvironmentNorGit_IsUnknown_AndDoesNotThrow', () => {
    expect(resolveBuildCommit(undefined, noGit)).toBe('unknown');
  });

  it.each(['not a hash', 'abc; rm -rf /', '<script>'])('resolveBuildCommit_EnvironmentThatIsNoHash_%s_IsIgnored', (value) => {
    expect(resolveBuildCommit(value, noGit)).toBe('unknown');
  });
});
