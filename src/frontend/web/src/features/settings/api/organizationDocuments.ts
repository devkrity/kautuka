import { z } from 'zod';
import { apiClient } from '@/lib/apiClient';

const path = '/settings/organization/documents';
const documentSchema = z.object({
  id: z.string().min(1),
  fileName: z.string().min(1),
  sectionCount: z.number().int().nonnegative(),
  updatedAt: z.string(),
  revision: z.number().int().positive(),
});

export type OrganizationDocument = z.infer<typeof documentSchema>;

function revisionPath({ id, revision }: OrganizationDocument) {
  return `${path}/${encodeURIComponent(id)}?revision=${revision}`;
}

export const organizationDocuments = {
  async list() {
    return documentSchema.array().parse((await apiClient.get<unknown>(path)).data);
  },
  async publish(file: File, original?: OrganizationDocument) {
    const form = new FormData();
    form.append('file', file);
    const response = original
      ? await apiClient.put<unknown>(revisionPath(original), form)
      : await apiClient.post<unknown>(path, form);
    return documentSchema.parse(response.data);
  },
  async withdraw(original: OrganizationDocument) {
    await apiClient.delete(revisionPath(original));
  },
};
