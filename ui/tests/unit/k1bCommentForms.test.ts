import { describe, expect, it } from 'vitest';

describe('K1b comment form rows', () => {
  const version = {
    versionId: 'v1', questionnaireId: 'q1', name: 'Assessment form', versionNumber: 2, textMode: 'AnswerList' as const, templates: [], questionnaire: '{"resourceType":"Questionnaire","item":[]}',
  };
  const comment = { postedOn: '2026-11-13T10:00:00Z', form: { questionnaireId: 'q1', versionId: 'v1', response: '{"resourceType":"QuestionnaireResponse"}' } };

  it('maps the answers and the form of their version to the rows the case page draws', async () => {
    const { commentFormRows } = await import('../../src/content/commentForms');

    const rows = commentFormRows(comment, [version]);

    expect(rows).toHaveLength(1);
    expect(rows[0]).toMatchObject({ questionnaireName: 'Assessment form', versionNumber: 2, response: comment.form.response });
  });

  it('shows no rows for a comment without a form, or whose version is not listed', async () => {
    const { commentFormRows } = await import('../../src/content/commentForms');

    expect(commentFormRows({ postedOn: comment.postedOn, form: null }, [version])).toEqual([]);
    expect(commentFormRows(comment, [])).toEqual([]);
    expect(commentFormRows(comment, undefined)).toEqual([]);
  });
});
