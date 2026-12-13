export interface WorkspaceFileReferenceQuery {
  start: number;
  end: number;
  rawPath: string;
  directoryPath: string;
  namePrefix: string;
}

// Keep text inference in sync with NaradRequestParsing. Leave the next #path's separator intact.
const workspaceReferencePattern = /(?<=^|[\s([{])#([^#\r\n]+)/g;
const hexColorPattern = /^(?:[0-9a-f]{3,4}|[0-9a-f]{6}|[0-9a-f]{8})[),.;:!?\]}]*(?:\s|$)/i;

export const normalizeWorkspaceFileReferencePath = (value: string): string =>
  value.replace(/\\/g, '/').replace(/^\/+/, '').trim();

export const extractWorkspaceFileReferencePaths = (text: string): string[] => {
  const references = new Set<string>();

  for (const match of text.matchAll(workspaceReferencePattern)) {
    const candidate = match[1] ?? '';
    if (hexColorPattern.test(candidate)) {
      continue;
    }

    const rawPath = normalizeWorkspaceFileReferencePath(candidate);
    if (!rawPath) {
      continue;
    }

    references.add(rawPath);
  }

  return [...references];
};

export const getWorkspaceFileReferenceQuery = (
  text: string,
  caretPosition: number
): WorkspaceFileReferenceQuery | null => {
  const boundedCaret = Math.max(0, Math.min(caretPosition, text.length));
  const prefix = text.slice(0, boundedCaret);
  const match = /(^|[\s([\{\n])#([^#\r\n]*)$/.exec(prefix);

  if (!match) {
    return null;
  }

  if ((match[2] ?? '').endsWith(' ')) {
    return null;
  }

  const rawPath = normalizeWorkspaceFileReferencePath(match[2] ?? '');
  const hashOffset = match[0].lastIndexOf('#');
  const start = boundedCaret - (match[0].length - hashOffset);
  const lastSlashIndex = rawPath.lastIndexOf('/');

  return {
    start,
    end: boundedCaret,
    rawPath,
    directoryPath: lastSlashIndex >= 0 ? rawPath.slice(0, lastSlashIndex) : '',
    namePrefix: lastSlashIndex >= 0 ? rawPath.slice(lastSlashIndex + 1) : rawPath,
  };
};

export const applyWorkspaceFileReferenceCompletion = (
  text: string,
  query: WorkspaceFileReferenceQuery,
  selectedPath: string,
  entryType: 'file' | 'directory'
): { text: string; caretPosition: number } => {
  const normalizedPath = normalizeWorkspaceFileReferencePath(selectedPath);
  // An explicit leading slash distinguishes a selected file such as #/abc from a color.
  const filePath = hexColorPattern.test(normalizedPath) ? `/${normalizedPath}` : normalizedPath;
  const completedReference = entryType === 'directory' ? `#${normalizedPath}/` : `#${filePath} `;
  const nextText = `${text.slice(0, query.start)}${completedReference}${text.slice(query.end)}`;

  return {
    text: nextText,
    caretPosition: query.start + completedReference.length,
  };
};
