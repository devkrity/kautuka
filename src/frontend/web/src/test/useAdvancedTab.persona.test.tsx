import { waitFor } from '@testing-library/dom';
import { act, renderHook } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

const { getAdvancedSettingsMock, saveAdvancedSettingsMock } = vi.hoisted(() => ({
  getAdvancedSettingsMock: vi.fn(),
  saveAdvancedSettingsMock: vi.fn(),
}));

vi.mock('@/features/settings', () => ({
  settingsAdmin: {
    getAdvancedSettings: getAdvancedSettingsMock,
    saveAdvancedSettings: saveAdvancedSettingsMock,
  },
}));

import type { AdvancedSettingsEntry } from '@/features/settings/types/settingsTypes';
import { useAdvancedTab } from '@/features/settings/hooks/useAdvancedTab';

describe('useAdvancedTab persona definitions behavior', () => {
  beforeEach(() => {
    vi.clearAllMocks();

    getAdvancedSettingsMock.mockResolvedValue({
      data: {
        helperSetup: { version: 1, sections: { identity: 'You are {helper_name}.', approval: 'Ask before acting.' }, defaults: { identity: 'You are {helper_name}.', approval: 'Ask before acting.' } },
        system: {
          logLevel: 'DEBUG',
          observability: {
            captureMessageContent: false,
          },
          updates: {
            releaseChannel: 'stable',
          },
          runtimeGrounding: {
            locale: 'en-US',
            timeZone: 'UTC',
          },
        },
        kautuka: {
          workspace: {
            baseRoot: '/var/lib/kautuka/workspaces',
          },
          sandbox: {
            image: 'kautuka-base:latest',
            defaultCpus: 2,
            defaultMemory: '4g',
            defaultTimeout: 120,
          },
          documentIngestion: {
            enabled: false,
            internalParserConnectorId: 'markitdown',
            internalParserToolName: 'convert_to_markdown',
            parserTimeoutSeconds: 30,
            parseRequiredExtensions: '.pdf,.docx,.pptx,.xlsx',
            pdfImageFallbackEnabled: false,
            visionRouteAllowed: false,
          },
        },
        personaDefinitions: {
          categories: ['general'],
          styles: ['professional'],
          tones: ['neutral'],
          verbosity_levels: ['concise'],
        },
        providerTypeCatalog: [
          {
            type: 'openai',
            friendlyName: 'OpenAI',
            defaultBaseUrl: 'https://api.openai.com/v1',
            defaultHttpTimeoutSeconds: 30,
            requiresApiKey: true,
            requiresBaseUrl: false,
            supportsHttpTimeoutSeconds: true,
            seedVersion: 1,
          },
        ],
        providerPathPolicy: {
          toolMinObservations: 5,
          toolNativeDemotionThreshold: 0.4,
          structuredJsonStrictPromotionThreshold: 0.9,
          structuredJsonMinObservations: 5,
          visionEnableThreshold: 0.8,
          observationDecayWindowDays: 30,
          responseCompatibilityEnabled: true,
        },
        memory: {
          embeddingsEnabled: false,
          factPersistThreshold: 0.7,
          factInjectThreshold: 0.6,
          maxInjectedFacts: 10,
          injectionTokenBudget: 1024,
        },
      },
    });

    saveAdvancedSettingsMock.mockImplementation(async (body) => ({ data: body }));
  });

  it('saves document permission only when changed and clears it on reset', async () => {
    const { result } = renderHook(() => useAdvancedTab());
    await waitFor(() => expect(result.current.loading).toBe(false));
    act(() => result.current.setDocumentConsent('profile-offer'));
    expect(result.current.dirtyTabs.memory).toBe(true);
    act(() => result.current.resetChanges());
    expect(result.current.documentConsent).toBe('');
    expect(result.current.dirtyTabs.memory).toBe(false);
    act(() => {
      result.current.setEmbeddingModelId('model');
      result.current.setEmbeddingsEnabled(true);
      result.current.setDocumentConsent('profile-offer');
    });
    await act(async () => result.current.save());
    expect(saveAdvancedSettingsMock.mock.calls[0][0].memory.organizationEmbeddingConsent).toBe('profile-offer');
    act(() => result.current.setMaxInjectedFacts('6'));
    await act(async () => result.current.save());
    expect(saveAdvancedSettingsMock.mock.calls[1][0].memory).not.toHaveProperty('organizationEmbeddingConsent');
  });

  it('defaults to three unreadable tool retries and saves zero', async () => {
    const { result } = renderHook(() => useAdvancedTab());
    await waitFor(() => expect(result.current.loading).toBe(false));
    expect(result.current.malformedToolCallRetries).toBe('3');

    act(() => result.current.setMalformedToolCallRetries('0'));
    expect(result.current.dirtyTabs.runtime).toBe(true);
    await act(async () => result.current.save());

    expect(saveAdvancedSettingsMock).toHaveBeenCalledWith(expect.objectContaining({
      system: expect.objectContaining({
        runtimeLimits: expect.objectContaining({ malformedToolCallRetries: 0 }),
      }),
    }));
    expect(result.current.malformedToolCallRetries).toBe('0');
  });

  it('loads compaction defaults and saves an edited exchange window and summary budget', async () => {
    const { result } = renderHook(() => useAdvancedTab());
    await waitFor(() => expect(result.current.loading).toBe(false));
    expect(result.current.compaction.compactionRecentExchanges).toBe('4');
    expect(result.current.compaction.compactionSummaryTokens).toBe('512');
    act(() => {
      result.current.setCompaction(current => ({ ...current, compactionRecentExchanges: '6', compactionSummaryTokens: '128', compactionImageTokens: '350' }));
    });
    expect(result.current.dirtyTabs.memory).toBe(true);
    await act(async () => result.current.save());
    expect(saveAdvancedSettingsMock).toHaveBeenCalledWith(expect.objectContaining({
      memory: expect.objectContaining({ compactionRecentExchanges: 6, compactionSummaryTokens: 128, compactionImageTokens: 350 }),
    }));
  });

  it('tracks shared wording and note formatting in the same save and discard flow', async () => {
    const { result } = renderHook(() => useAdvancedTab());
    await waitFor(() => expect(result.current.loading).toBe(false));
    const original = result.current.helperSetup!;
    act(() => {
      result.current.setHelperSetup({ ...original, sections: { ...original.sections, approval: 'Ask the person first.' } });
      result.current.setNoteLength('180');
      result.current.setNoteCategories('general, preferences');
    });
    expect(result.current.dirtyTabs['helper-instructions']).toBe(true);
    expect(result.current.dirtyTabs.memory).toBe(true);
    act(() => result.current.resetChanges());
    expect(result.current.helperSetup).toEqual(original);
    expect(result.current.hasUnsavedChanges).toBe(false);
    act(() => result.current.setHelperSetup({ ...original, sections: { ...original.sections, approval: 'Ask the person first.' } }));
    await act(async () => result.current.save());
    expect(saveAdvancedSettingsMock).toHaveBeenCalledWith(expect.objectContaining({ helperSetup: expect.objectContaining({ sections: expect.objectContaining({ approval: 'Ask the person first.' }) }) }));
    expect(result.current.hasUnsavedChanges).toBe(false);
  });

  it('loads persona definitions into editable form state', async () => {
    const { result } = renderHook(() => useAdvancedTab());

    await waitFor(() => expect(result.current.loading).toBe(false));

    expect(result.current.releaseChannel).toBe('stable');
    expect(result.current.locale).toBe('en-US');
    expect(result.current.timeZone).toBe('UTC');
    expect(result.current.personaStyles).toBe('professional');
    expect(result.current.personaTones).toBe('neutral');
    expect(result.current.personaVerbosityLevels).toBe('concise');
  });

  it('saves persona definitions through the aggregate advanced settings payload', async () => {
    const { result } = renderHook(() => useAdvancedTab());
    await waitFor(() => expect(result.current.loading).toBe(false));

    act(() => {
      result.current.setPersonaStyles('professional, analytical');
      result.current.setPersonaTones('neutral');
      result.current.setPersonaVerbosityLevels('concise');
    });

    await act(async () => {
      await result.current.save();
    });

    expect(saveAdvancedSettingsMock).toHaveBeenCalledWith(
      expect.objectContaining({
        personaDefinitions: {
          categories: ['general'],
          styles: ['professional', 'analytical'],
          tones: ['neutral'],
          verbosity_levels: ['concise'],
        },
      })
    );
  });

  it('tracks dirty tabs and clears them after a successful aggregate save', async () => {
    const { result } = renderHook(() => useAdvancedTab());
    await waitFor(() => expect(result.current.loading).toBe(false));

    act(() => {
      result.current.setReleaseChannel('preview');
      result.current.setLocale('en-GB');
    });

    expect(result.current.hasUnsavedChanges).toBe(true);
    expect(result.current.dirtyTabs.updates).toBe(true);
    expect(result.current.dirtyTabs.runtime).toBe(true);

    await act(async () => {
      await result.current.save();
    });

    expect(saveAdvancedSettingsMock).toHaveBeenCalledWith(
      expect.objectContaining({
        system: expect.objectContaining({
          observability: expect.objectContaining({
            captureMessageContent: false,
          }),
          updates: {
            releaseChannel: 'preview',
          },
          runtimeGrounding: {
            locale: 'en-GB',
            timeZone: 'UTC',
          },
        }),
      })
    );
    expect(result.current.releaseChannel).toBe('preview');
    expect(result.current.locale).toBe('en-GB');
    expect(result.current.hasUnsavedChanges).toBe(false);
    expect(result.current.dirtyTabs.updates).toBe(false);
    expect(result.current.dirtyTabs.runtime).toBe(false);
  });

  it('saves provider catalog edits through the aggregate advanced settings payload', async () => {
    const { result } = renderHook(() => useAdvancedTab());
    await waitFor(() => expect(result.current.loading).toBe(false));

    act(() => {
      result.current.setProviderTypeCatalog([
        {
          ...result.current.providerTypeCatalog[0],
          defaultBaseUrl: 'https://proxy.example/v1',
          defaultHttpTimeoutSeconds: 45,
        },
      ]);
    });

    expect(result.current.dirtyTabs['provider-catalog']).toBe(true);

    await act(async () => {
      await result.current.save();
    });

    expect(saveAdvancedSettingsMock).toHaveBeenCalledWith(
      expect.objectContaining({
        providerTypeCatalog: [
          expect.objectContaining({
            type: 'openai',
            defaultBaseUrl: 'https://proxy.example/v1',
            defaultHttpTimeoutSeconds: 45,
          }),
        ],
      })
    );
    expect(result.current.dirtyTabs['provider-catalog']).toBe(false);
  });
  it('leaves legacy sandbox entries visible and omits them from unrelated saves until edited', async () => {
    const response = await getAdvancedSettingsMock() as { data: AdvancedSettingsEntry };
    const legacy = { HTTP_PROXY: 'http://legacy.invalid', 'BAD-NAME': 'old', BROKEN: 'one\nline' };
    response.data.kautuka.sandbox.containerEnvironment = legacy;
    response.data.kautuka.sandbox.notices = ['Remove HTTP_PROXY from Sandbox environment settings.'];
    getAdvancedSettingsMock.mockResolvedValue(response);
    saveAdvancedSettingsMock.mockImplementation(async (body: AdvancedSettingsEntry) => ({
      data: {
        ...body,
        kautuka: { ...body.kautuka, sandbox: {
          ...body.kautuka.sandbox,
          containerEnvironment: body.kautuka.sandbox.containerEnvironment ?? legacy,
          notices: body.kautuka.sandbox.containerEnvironment ? [] : response.data.kautuka.sandbox.notices,
        } },
      },
    }));
    const { result } = renderHook(() => useAdvancedTab());
    await waitFor(() => expect(result.current.loading).toBe(false));
    act(() => result.current.setLocale('en-GB'));
    await act(async () => { await result.current.save(); });
    expect(saveAdvancedSettingsMock).toHaveBeenCalledTimes(1);
    const submitted = saveAdvancedSettingsMock.mock.calls[0]?.[0] as AdvancedSettingsEntry;
    expect(submitted.kautuka.sandbox).not.toHaveProperty('containerEnvironment');
    expect(result.current.sandboxEnvironment).toContain('BAD-NAME=old');
    expect(result.current.sandboxEnvironment).toContain('BROKEN=one\nline');
    expect(result.current.kautukaSettings?.sandbox.notices).toHaveLength(1);

    act(() => result.current.setSandboxEnvironment('PYTHONPATH=/custom/python'));
    await act(async () => { await result.current.save(); });
    const edited = saveAdvancedSettingsMock.mock.calls[1]?.[0] as AdvancedSettingsEntry;
    expect(edited.kautuka.sandbox.containerEnvironment).toEqual({ PYTHONPATH: '/custom/python' });
    expect(result.current.kautukaSettings?.sandbox.notices).toEqual([]);
  });

});
