import { describe, expect, it } from 'vitest';
import { agentSkillAttachmentSchema, normalizeAgentSkillAttachments } from '@/features/skills/schemas/skillSchema';

describe('skill attachment execution context', () => {
  const attachment = { skillId: 'calendar', mode: 'trusted' };

  it('isolates an attachment with an omitted context in both readers', () => {
    const expected = { ...attachment, context: 'OwnContext' };
    expect(agentSkillAttachmentSchema.parse(attachment)).toEqual(expected);
    expect(normalizeAgentSkillAttachments([attachment])).toEqual([expected]);
  });

  it.each([null, '', 'unknown', 'OwnContextWithAgentFiles'])('isolates an attachment with invalid stored context %j', (context) => {
    expect(normalizeAgentSkillAttachments([{ ...attachment, context }])).toEqual([
      { ...attachment, context: 'OwnContext' },
    ]);
  });

  it.each(['OwnContext', 'OwnContextWithReadOnlyAgentFiles', 'OwnContextWithEditableAgentFiles', 'AgentContext'])('preserves explicit %s', (context) => {
    const record = { ...attachment, context };
    expect(agentSkillAttachmentSchema.parse(record)).toEqual(record);
    expect(normalizeAgentSkillAttachments([record])).toEqual([record]);
  });
});
