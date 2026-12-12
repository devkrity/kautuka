import { z } from 'zod';
import { apiClient } from '@/lib/apiClient';

const path = '/settings/organization/knowledge';
export const titleLimit = 120;
export const contentLimit = 2000;
const factSchema = z.object({
  id: z.string().min(1),
  title: z.string().min(1).max(titleLimit),
  content: z.string().min(1).max(contentLimit),
  updatedAt: z.string(),
  revision: z.number().int().positive(),
});

export type OrganizationFact = z.infer<typeof factSchema>;

export const organizationKnowledge = {
  async list() {
    return factSchema.array().parse((await apiClient.get<unknown>(path)).data);
  },
  async save(fields: Pick<OrganizationFact, 'title' | 'content'>, original?: OrganizationFact) {
    const response = original
      ? await apiClient.put<unknown>(`${path}/${encodeURIComponent(original.id)}`, {
          ...fields,
          revision: original.revision,
        })
      : await apiClient.post<unknown>(path, fields);
    return factSchema.parse(response.data);
  },
  async remove({ id, revision }: OrganizationFact) {
    await apiClient.delete(`${path}/${encodeURIComponent(id)}?revision=${revision}`);
  },
};
