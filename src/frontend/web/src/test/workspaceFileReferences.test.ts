import { describe, expect, it } from 'vitest';
import {
  applyWorkspaceFileReferenceCompletion,
  extractWorkspaceFileReferencePaths,
  getWorkspaceFileReferenceQuery,
} from '../features/chat/utils/workspaceFileReferences';

describe('workspace file references in prompts containing colors', () => {
  it('leaves CSS colors in the prompt without trying to attach files', () => {
    expect(extractWorkspaceFileReferencePaths('Use #582C83 and #FFB000.')).toEqual([]);
    expect(extractWorkspaceFileReferencePaths('#abc (#aB09), [#12ac34] and #ff00FF80;')).toEqual(
      []
    );
  });

  it('retains real files, including hex prefixes and paths with spaces', () => {
    const text = '#abc #report.txt #abc.txt #abcdef/weekly notes.txt #12345 #abcde12 #abc123XYZ';
    expect(extractWorkspaceFileReferencePaths(text)).toEqual([
      'report.txt',
      'abc.txt',
      'abcdef/weekly notes.txt',
      '12345',
      'abcde12',
      'abc123XYZ',
    ]);
  });

  it.each([
    ['abc', '#/abc '],
    ['abcd notes.txt', '#/abcd notes.txt '],
    ['abc.txt', '#abc.txt '],
    ['abcdef/report.txt', '#abcdef/report.txt '],
  ])('keeps a selected file named %s unambiguous', (name, expected) => {
    const query = getWorkspaceFileReferenceQuery('#', 1);
    expect(query).not.toBeNull();
    if (!query) throw new Error('Missing picker query');
    const result = applyWorkspaceFileReferenceCompletion('#', query, name, 'file');
    expect(result).toEqual({ text: expected, caretPosition: expected.length });
    expect(extractWorkspaceFileReferencePaths(result.text)).toEqual([name]);
  });
});
