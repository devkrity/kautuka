import { settingsAdmin } from '@/features/settings';
import { useEffect, useMemo, useState } from 'react';
import type {
  AdvancedSettingsEntry,
  HelperSetupSettings,
  KautukaInfrastructureSettingsEntry,
  ProviderCatalogEntry,
  SystemSettingsEntry,
} from '../types/settingsTypes';
import { apiError, DEFAULT_MALFORMED_TOOL_CALL_RETRIES, normalizePersonaDefinitions, normalizeSystemRuntimeLimits } from '../utils/settingsUtils';

type AdvancedSettingsTabKey =
  | 'workspace'
  | 'document-ingestion'
  | 'updates'
  | 'helper-instructions'
  | 'runtime'
  | 'observability'
  | 'persona'
  | 'provider-catalog'
  | 'provider-path'
  | 'memory';

export const compactionFields = [
  ['compactionRecentExchanges', 'Recent exchanges to keep', 4],
  ['compactionSummaryTokens', 'Summary output tokens', 512],
  ['compactionImageTokens', 'Estimated tokens per image', 512],
  ['compactionPdfPageTokens', 'Estimated tokens per PDF page', 768],
  ['compactionAutoTimeoutSeconds', 'Automatic compaction timeout (seconds)', 60],
  ['compactionAutoRequestLimit', 'Maximum automatic summary requests', 6],
  ['compactionDefaultWindowTokens', 'Default model context window', 32000],
] as const;

type CompactionField = (typeof compactionFields)[number][0];

type AdvancedSettingsDraft = {
  captureMessageContent: boolean;
  logLevel: string;
  releaseChannel: 'stable' | 'preview';
  locale: string;
  timeZone: string;
  modelTimeoutSeconds: string;
  maxRunDurationSeconds: string;
  hitlExpirySeconds: string;
  hitlExpiryAction: 'inform' | 'retry' | 'abort';
  allowMultipleToolCalls: boolean;
  allowConcurrentInvocation: boolean;
  maxParallelTools: string;
  malformedToolCallRetries: string;
  sandboxImage: string;
  sandboxCpus: string;
  sandboxMemory: string;
  sandboxTimeout: string;
  sandboxEnvironment: string;
  documentIngestionEnabled: boolean;
  internalParserConnectorId: string;
  internalParserToolName: string;
  parserTimeoutSeconds: string;
  parseRequiredExtensions: string;
  pdfImageFallbackEnabled: boolean;
  visionRouteAllowed: boolean;
  personaCategories: string;
  personaStyles: string;
  personaTones: string;
  personaVerbosityLevels: string;
  providerCatalogSignature: string;
  toolMinObservations: string;
  toolNativeDemotionThreshold: string;
  structuredJsonStrictPromotionThreshold: string;
  structuredJsonMinObservations: string;
  visionEnableThreshold: string;
  observationDecayWindowDays: string;
  responseCompatibilityEnabled: boolean;
  embeddingsEnabled: boolean;
  factPersistThreshold: string;
  factInjectThreshold: string;
  maxInjectedFacts: string;
  injectionTokenBudget: string;
  noteLength: string;
  noteCategories: string;
  compaction: Partial<Record<CompactionField, string>>;
  embeddingModelId: string;
  documentConsent: string;
  sessionCompactionModelId: string;
};

const emptyDirtyTabs: Record<AdvancedSettingsTabKey, boolean> = {
  workspace: false,
  'document-ingestion': false,
  updates: false,
  'helper-instructions': false,
  runtime: false,
  observability: false,
  persona: false,
  'provider-catalog': false,
  'provider-path': false,
  memory: false,
};

function parseCsvList(input: string): string[] {
  const values = input
    .split(',')
    .map((part) => part.trim())
    .filter((part) => part.length > 0);

  return values.length > 0 ? values : [];
}

function normalizeProviderCatalog(entries: ProviderCatalogEntry[]): ProviderCatalogEntry[] {
  return [...entries]
    .map((entry) => ({
      ...entry,
      defaultBaseUrl: entry.defaultBaseUrl ?? null,
      defaultHttpTimeoutSeconds: entry.defaultHttpTimeoutSeconds ?? null,
    }))
    .sort((left, right) => left.type.localeCompare(right.type));
}

function providerCatalogSignature(entries: ProviderCatalogEntry[]): string {
  return JSON.stringify(
    normalizeProviderCatalog(entries).map((entry) => ({
      type: entry.type,
      friendlyName: entry.friendlyName,
      defaultBaseUrl: entry.defaultBaseUrl ?? null,
      defaultHttpTimeoutSeconds: entry.defaultHttpTimeoutSeconds ?? null,
    }))
  );
}

function buildDraft(settings: AdvancedSettingsEntry): AdvancedSettingsDraft {
  const personaDefinitions = normalizePersonaDefinitions(settings.personaDefinitions);

  return {
    captureMessageContent: Boolean(settings.system.observability.captureMessageContent),
    logLevel: String(settings.system.logLevel || 'DEBUG').toUpperCase(),
    releaseChannel: settings.system.updates.releaseChannel === 'preview' ? 'preview' : 'stable',
    locale: settings.system.runtimeGrounding?.locale ?? 'en-US',
    timeZone: settings.system.runtimeGrounding?.timeZone ?? 'UTC',
    modelTimeoutSeconds: String(settings.system.runtimeLimits?.modelTimeoutSeconds ?? 300),
    maxRunDurationSeconds: String(settings.system.runtimeLimits?.maxRunDurationSeconds ?? 0),
    hitlExpirySeconds: String(settings.system.runtimeLimits?.hitlExpirySeconds ?? 0),
    hitlExpiryAction:
      settings.system.runtimeLimits?.hitlExpiryAction === 'inform' ||
      settings.system.runtimeLimits?.hitlExpiryAction === 'retry'
        ? settings.system.runtimeLimits.hitlExpiryAction
        : 'abort',
    allowMultipleToolCalls: settings.system.runtimeLimits?.allowMultipleToolCalls !== false,
    allowConcurrentInvocation: Boolean(settings.system.runtimeLimits?.allowConcurrentInvocation),
    maxParallelTools: String(settings.system.runtimeLimits?.maxParallelTools ?? 0),
    malformedToolCallRetries: String(settings.system.runtimeLimits?.malformedToolCallRetries ?? DEFAULT_MALFORMED_TOOL_CALL_RETRIES),
    sandboxImage: settings.kautuka.sandbox.image ?? 'kautuka-base:latest',
    sandboxCpus: String(settings.kautuka.sandbox.defaultCpus ?? 2),
    sandboxMemory: settings.kautuka.sandbox.defaultMemory ?? '4g',
    sandboxTimeout: String(settings.kautuka.sandbox.defaultTimeout ?? 120),
    sandboxEnvironment: Object.entries(settings.kautuka.sandbox.containerEnvironment ?? {}).map(([key, value]) => key + '=' + value).join('\n'),
    documentIngestionEnabled: Boolean(settings.kautuka.documentIngestion.enabled),
    internalParserConnectorId:
      settings.kautuka.documentIngestion.internalParserConnectorId ?? 'markitdown',
    internalParserToolName:
      settings.kautuka.documentIngestion.internalParserToolName ?? 'convert_to_markdown',
    parserTimeoutSeconds: String(settings.kautuka.documentIngestion.parserTimeoutSeconds ?? 30),
    parseRequiredExtensions:
      settings.kautuka.documentIngestion.parseRequiredExtensions ?? '.pdf,.docx,.pptx,.xlsx',
    pdfImageFallbackEnabled: Boolean(settings.kautuka.documentIngestion.pdfImageFallbackEnabled),
    visionRouteAllowed: Boolean(settings.kautuka.documentIngestion.visionRouteAllowed),
    personaCategories: (personaDefinitions.categories ?? ['general']).join(', '),
    personaStyles: personaDefinitions.styles.join(', '),
    personaTones: personaDefinitions.tones.join(', '),
    personaVerbosityLevels: personaDefinitions.verbosity_levels.join(', '),
    providerCatalogSignature: providerCatalogSignature(settings.providerTypeCatalog),
    toolMinObservations: String(settings.providerPathPolicy.toolMinObservations),
    toolNativeDemotionThreshold: String(settings.providerPathPolicy.toolNativeDemotionThreshold),
    structuredJsonStrictPromotionThreshold: String(
      settings.providerPathPolicy.structuredJsonStrictPromotionThreshold
    ),
    structuredJsonMinObservations: String(
      settings.providerPathPolicy.structuredJsonMinObservations
    ),
    visionEnableThreshold: String(settings.providerPathPolicy.visionEnableThreshold),
    observationDecayWindowDays: String(settings.providerPathPolicy.observationDecayWindowDays),
    responseCompatibilityEnabled: Boolean(
      settings.providerPathPolicy.responseCompatibilityEnabled
    ),
    embeddingsEnabled: Boolean(settings.memory.embeddingsEnabled),
    factPersistThreshold: String(settings.memory.factPersistThreshold),
    factInjectThreshold: String(settings.memory.factInjectThreshold),
    maxInjectedFacts: String(settings.memory.maxInjectedFacts),
    injectionTokenBudget: String(settings.memory.injectionTokenBudget),
    noteLength: String(settings.memory.noteLength ?? ''),
    noteCategories: settings.memory.noteCategories ?? '',
    compaction: Object.fromEntries(compactionFields.map(([key, , fallback]) => [key, String(settings.memory[key] ?? fallback)])),
    embeddingModelId: settings.memory.embeddingModelId ?? '',
    documentConsent: settings.memory.organizationEmbeddingStatus && settings.memory.organizationEmbeddingStatus !== 'off'
      ? settings.memory.organizationEmbeddingOffer ?? '' : '',
    sessionCompactionModelId: settings.memory.sessionCompactionModelId ?? '',
  };
}

function haveFieldsChanged(
  baselineDraft: AdvancedSettingsDraft | null,
  currentDraft: AdvancedSettingsDraft,
  keys: ReadonlyArray<keyof AdvancedSettingsDraft>
): boolean {
  if (!baselineDraft) {
    return false;
  }

  return keys.some((key) => Reflect.get(baselineDraft, key) !== Reflect.get(currentDraft, key));
}

export function useAdvancedTab() {
  const [helperSetup, setHelperSetup] = useState<HelperSetupSettings | null>(null);
  const [savedHelperSetup, setSavedHelperSetup] = useState<HelperSetupSettings | null>(null);
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const [result, setResult] = useState<{ success: boolean; message: string } | null>(null);
  const [systemSettings, setSystemSettings] = useState<SystemSettingsEntry | null>(null);
  const [kautukaSettings, setKautukaSettings] = useState<KautukaInfrastructureSettingsEntry | null>(
    null
  );
  const [captureMessageContent, setCaptureMessageContent] = useState(false);
  const [logLevel, setLogLevel] = useState('DEBUG');
  const [releaseChannel, setReleaseChannel] = useState<'stable' | 'preview'>('stable');
  const [locale, setLocale] = useState('en-US');
  const [timeZone, setTimeZone] = useState('UTC');
  const [modelTimeoutSeconds, setModelTimeoutSeconds] = useState('300');
  const [maxRunDurationSeconds, setMaxRunDurationSeconds] = useState('0');
  const [hitlExpirySeconds, setHitlExpirySeconds] = useState('0');
  const [hitlExpiryAction, setHitlExpiryAction] = useState<'inform' | 'retry' | 'abort'>('abort');
  const [allowMultipleToolCalls, setAllowMultipleToolCalls] = useState(true);
  const [allowConcurrentInvocation, setAllowConcurrentInvocation] = useState(false);
  const [maxParallelTools, setMaxParallelTools] = useState('0');
  const [malformedToolCallRetries, setMalformedToolCallRetries] = useState(String(DEFAULT_MALFORMED_TOOL_CALL_RETRIES));
  const [sandboxImage, setSandboxImage] = useState('kautuka-base:latest');
  const [sandboxCpus, setSandboxCpus] = useState('2');
  const [sandboxMemory, setSandboxMemory] = useState('4g');
  const [sandboxTimeout, setSandboxTimeout] = useState('120');
  const [sandboxEnvironment, setSandboxEnvironment] = useState('');
  const [documentIngestionEnabled, setDocumentIngestionEnabled] = useState(true);
  const [internalParserConnectorId, setInternalParserConnectorId] = useState('markitdown');
  const [internalParserToolName, setInternalParserToolName] = useState('convert_to_markdown');
  const [parserTimeoutSeconds, setParserTimeoutSeconds] = useState('30');
  const [parseRequiredExtensions, setParseRequiredExtensions] = useState('.pdf,.docx,.pptx,.xlsx');
  const [pdfImageFallbackEnabled, setPdfImageFallbackEnabled] = useState(false);
  const [visionRouteAllowed, setVisionRouteAllowed] = useState(false);
  const [personaCategories, setPersonaCategories] = useState('general');
  const [personaStyles, setPersonaStyles] = useState('');
  const [personaTones, setPersonaTones] = useState('');
  const [personaVerbosityLevels, setPersonaVerbosityLevels] = useState('');
  const [providerTypeCatalog, setProviderTypeCatalog] = useState<ProviderCatalogEntry[]>([]);
  const [toolMinObservations, setToolMinObservations] = useState('5');
  const [toolNativeDemotionThreshold, setToolNativeDemotionThreshold] = useState('0.4');
  const [structuredJsonStrictPromotionThreshold, setStructuredJsonStrictPromotionThreshold] =
    useState('0.9');
  const [structuredJsonMinObservations, setStructuredJsonMinObservations] = useState('5');
  const [visionEnableThreshold, setVisionEnableThreshold] = useState('0.8');
  const [observationDecayWindowDays, setObservationDecayWindowDays] = useState('30');
  const [responseCompatibilityEnabled, setResponseCompatibilityEnabled] = useState(true);
  const [embeddingsEnabled, setEmbeddingsEnabled] = useState(false);
  const [factPersistThreshold, setFactPersistThreshold] = useState('0.7');
  const [factInjectThreshold, setFactInjectThreshold] = useState('0.6');
  const [maxInjectedFacts, setMaxInjectedFacts] = useState('10');
  const [injectionTokenBudget, setInjectionTokenBudget] = useState('1024');
  const [noteLength, setNoteLength] = useState('');
  const [noteCategories, setNoteCategories] = useState('');
  const [compaction, setCompaction] = useState<Partial<Record<CompactionField, string>>>({});
  const [embeddingModelId, setEmbeddingModelId] = useState('');
  const [documentConsent, setDocumentConsent] = useState('');
  const [sessionCompactionModelId, setSessionCompactionModelId] = useState('');
  const [baselineDraft, setBaselineDraft] = useState<AdvancedSettingsDraft | null>(null);

  const applyDraft = (draft: AdvancedSettingsDraft) => {
    setCaptureMessageContent(draft.captureMessageContent);
    setLogLevel(draft.logLevel);
    setReleaseChannel(draft.releaseChannel);
    setLocale(draft.locale);
    setTimeZone(draft.timeZone);
    setModelTimeoutSeconds(draft.modelTimeoutSeconds);
    setMaxRunDurationSeconds(draft.maxRunDurationSeconds);
    setHitlExpirySeconds(draft.hitlExpirySeconds);
    setHitlExpiryAction(draft.hitlExpiryAction);
    setAllowMultipleToolCalls(draft.allowMultipleToolCalls);
    setAllowConcurrentInvocation(draft.allowConcurrentInvocation);
    setMaxParallelTools(draft.maxParallelTools);
    setMalformedToolCallRetries(draft.malformedToolCallRetries);
    setSandboxImage(draft.sandboxImage);
    setSandboxCpus(draft.sandboxCpus);
    setSandboxMemory(draft.sandboxMemory);
    setSandboxTimeout(draft.sandboxTimeout);
    setSandboxEnvironment(draft.sandboxEnvironment);
    setDocumentIngestionEnabled(draft.documentIngestionEnabled);
    setInternalParserConnectorId(draft.internalParserConnectorId);
    setInternalParserToolName(draft.internalParserToolName);
    setParserTimeoutSeconds(draft.parserTimeoutSeconds);
    setParseRequiredExtensions(draft.parseRequiredExtensions);
    setPdfImageFallbackEnabled(draft.pdfImageFallbackEnabled);
    setVisionRouteAllowed(draft.visionRouteAllowed);
    setPersonaCategories(draft.personaCategories);
    setPersonaStyles(draft.personaStyles);
    setPersonaTones(draft.personaTones);
    setPersonaVerbosityLevels(draft.personaVerbosityLevels);
    setToolMinObservations(draft.toolMinObservations);
    setToolNativeDemotionThreshold(draft.toolNativeDemotionThreshold);
    setStructuredJsonStrictPromotionThreshold(draft.structuredJsonStrictPromotionThreshold);
    setStructuredJsonMinObservations(draft.structuredJsonMinObservations);
    setVisionEnableThreshold(draft.visionEnableThreshold);
    setObservationDecayWindowDays(draft.observationDecayWindowDays);
    setResponseCompatibilityEnabled(draft.responseCompatibilityEnabled);
    setEmbeddingsEnabled(draft.embeddingsEnabled);
    setFactPersistThreshold(draft.factPersistThreshold);
    setFactInjectThreshold(draft.factInjectThreshold);
    setMaxInjectedFacts(draft.maxInjectedFacts);
    setInjectionTokenBudget(draft.injectionTokenBudget);
    setNoteLength(draft.noteLength);
    setNoteCategories(draft.noteCategories);
    setCompaction(draft.compaction);
    setEmbeddingModelId(draft.embeddingModelId);
    setDocumentConsent(draft.documentConsent);
    setSessionCompactionModelId(draft.sessionCompactionModelId);
  };

  const applyAdvancedSettings = (settings: AdvancedSettingsEntry) => {
    setHelperSetup(settings.helperSetup ?? null);
    setSavedHelperSetup(settings.helperSetup ?? null);
    setSystemSettings(settings.system);
    setKautukaSettings(settings.kautuka);
    setProviderTypeCatalog(normalizeProviderCatalog(settings.providerTypeCatalog));
    const draft = buildDraft(settings);
    applyDraft(draft);
    setBaselineDraft(draft);
  };

  const currentDraft = useMemo<AdvancedSettingsDraft>(
    () => ({
      captureMessageContent,
      logLevel,
      releaseChannel,
      locale,
      timeZone,
      modelTimeoutSeconds,
      maxRunDurationSeconds,
      hitlExpirySeconds,
      hitlExpiryAction,
      allowMultipleToolCalls,
      allowConcurrentInvocation,
      maxParallelTools,
      malformedToolCallRetries,
      sandboxImage,
      sandboxCpus,
      sandboxMemory,
      sandboxTimeout,
      sandboxEnvironment,
      documentIngestionEnabled,
      internalParserConnectorId,
      internalParserToolName,
      parserTimeoutSeconds,
      parseRequiredExtensions,
      pdfImageFallbackEnabled,
      visionRouteAllowed,
      personaCategories,
    personaStyles,
      personaTones,
      personaVerbosityLevels,
      providerCatalogSignature: providerCatalogSignature(providerTypeCatalog),
      toolMinObservations,
      toolNativeDemotionThreshold,
      structuredJsonStrictPromotionThreshold,
      structuredJsonMinObservations,
      visionEnableThreshold,
      observationDecayWindowDays,
      responseCompatibilityEnabled,
      embeddingsEnabled,
      factPersistThreshold,
      factInjectThreshold,
      maxInjectedFacts,
      injectionTokenBudget,
      noteLength,
      noteCategories,
      compaction,
      embeddingModelId, documentConsent,
    sessionCompactionModelId,
    }),
    [
      captureMessageContent,
      documentIngestionEnabled,
      embeddingsEnabled,
      factInjectThreshold,
      factPersistThreshold,
      injectionTokenBudget,
      internalParserConnectorId,
      internalParserToolName,
      locale,
      logLevel,
      maxInjectedFacts,
      maxRunDurationSeconds,
      modelTimeoutSeconds,
      hitlExpiryAction,
      hitlExpirySeconds,
      allowMultipleToolCalls,
      allowConcurrentInvocation,
      maxParallelTools,
      malformedToolCallRetries,
      observationDecayWindowDays,
      parseRequiredExtensions,
      parserTimeoutSeconds,
      pdfImageFallbackEnabled,
      personaCategories,
    personaStyles,
      personaTones,
      personaVerbosityLevels,
      providerTypeCatalog,
      responseCompatibilityEnabled,
      releaseChannel,
      sandboxCpus,
      sandboxImage,
      sandboxMemory,
      sandboxTimeout,
      sandboxEnvironment,
      noteLength,
      noteCategories,
      compaction,
      embeddingModelId, documentConsent,
      sessionCompactionModelId,
      structuredJsonMinObservations,
      structuredJsonStrictPromotionThreshold,
      timeZone,
      toolMinObservations,
      toolNativeDemotionThreshold,
      visionEnableThreshold,
      visionRouteAllowed,
    ]
  );

  const dirtyTabs = useMemo<Record<AdvancedSettingsTabKey, boolean>>(
    () => ({
      'helper-instructions': JSON.stringify(helperSetup?.sections) !== JSON.stringify(savedHelperSetup?.sections),
      workspace: haveFieldsChanged(baselineDraft, currentDraft, [
        'sandboxImage',
        'sandboxCpus',
        'sandboxMemory',
        'sandboxTimeout',
        'sandboxEnvironment',
      ]),
      'document-ingestion': haveFieldsChanged(baselineDraft, currentDraft, [
        'documentIngestionEnabled',
        'internalParserConnectorId',
        'internalParserToolName',
        'parserTimeoutSeconds',
        'parseRequiredExtensions',
        'pdfImageFallbackEnabled',
        'visionRouteAllowed',
      ]),
      updates: haveFieldsChanged(baselineDraft, currentDraft, ['releaseChannel']),
      runtime: haveFieldsChanged(baselineDraft, currentDraft, [
        'locale',
        'timeZone',
        'modelTimeoutSeconds',
        'maxRunDurationSeconds',
        'hitlExpirySeconds',
        'hitlExpiryAction',
        'allowMultipleToolCalls',
        'allowConcurrentInvocation',
        'maxParallelTools',
        'malformedToolCallRetries',
      ]),
      observability: haveFieldsChanged(baselineDraft, currentDraft, [
        'captureMessageContent',
        'logLevel',
      ]),
      persona: haveFieldsChanged(baselineDraft, currentDraft, [
        'personaCategories',
        'personaStyles',
        'personaTones',
        'personaVerbosityLevels',
      ]),
      'provider-catalog': haveFieldsChanged(baselineDraft, currentDraft, [
        'providerCatalogSignature',
      ]),
      'provider-path': haveFieldsChanged(baselineDraft, currentDraft, [
        'toolMinObservations',
        'toolNativeDemotionThreshold',
        'structuredJsonStrictPromotionThreshold',
        'structuredJsonMinObservations',
        'visionEnableThreshold',
        'observationDecayWindowDays',
        'responseCompatibilityEnabled',
      ]),
      memory: haveFieldsChanged(baselineDraft, currentDraft, [
        'embeddingsEnabled',
        'factPersistThreshold',
        'factInjectThreshold',
        'maxInjectedFacts',
        'injectionTokenBudget',
        'noteLength',
        'noteCategories',
        'embeddingModelId',
        'documentConsent',
        'sessionCompactionModelId',
      ]) || (baselineDraft !== null && JSON.stringify(baselineDraft.compaction) !== JSON.stringify(currentDraft.compaction)),
    }),
    [baselineDraft, currentDraft, helperSetup, savedHelperSetup]
  );

  const dirtyTabCount = useMemo(() => Object.values(dirtyTabs).filter(Boolean).length, [dirtyTabs]);

  const hasUnsavedChanges = dirtyTabCount > 0;

  const buildPayload = (): AdvancedSettingsEntry => ({
    ...(dirtyTabs['helper-instructions'] && helperSetup ? { helperSetup } : {}),
    system: {
      logLevel,
      observability: {
        captureMessageContent,
      },
      updates: {
        releaseChannel,
      },
      runtimeGrounding: {
        locale,
        timeZone,
      },
      runtimeLimits: normalizeSystemRuntimeLimits({
        modelTimeoutSeconds: Number.parseInt(modelTimeoutSeconds, 10),
        maxRunDurationSeconds: Number.parseInt(maxRunDurationSeconds, 10),
        hitlExpirySeconds: Number.parseInt(hitlExpirySeconds, 10),
        hitlExpiryAction,
        allowMultipleToolCalls,
        allowConcurrentInvocation,
        maxParallelTools: Number.parseInt(maxParallelTools, 10),
        malformedToolCallRetries: Number.parseInt(malformedToolCallRetries, 10),
      }),
    },
    kautuka: {
      workspace: {
        baseRoot: kautukaSettings?.workspace.baseRoot ?? '',
      },
      sandbox: {
        image: sandboxImage,
        defaultCpus: Number.parseInt(sandboxCpus, 10) || 2,
        defaultMemory: sandboxMemory,
        defaultTimeout: Number.parseInt(sandboxTimeout, 10) || 120,
        ...(sandboxEnvironment !== baselineDraft?.sandboxEnvironment
          ? { containerEnvironment: parseSandboxEnvironment(sandboxEnvironment) }
          : {}),
      },
      documentIngestion: {
        enabled: documentIngestionEnabled,
        internalParserConnectorId,
        internalParserToolName,
        parserTimeoutSeconds: Number.parseInt(parserTimeoutSeconds, 10) || 30,
        parseRequiredExtensions,
        pdfImageFallbackEnabled,
        visionRouteAllowed,
      },
    },
    personaDefinitions: {
      categories: parseCsvList(personaCategories),
      styles: parseCsvList(personaStyles),
      tones: parseCsvList(personaTones),
      verbosity_levels: parseCsvList(personaVerbosityLevels),
    },
    providerTypeCatalog: normalizeProviderCatalog(providerTypeCatalog),
    providerPathPolicy: {
      toolMinObservations: Number.parseInt(toolMinObservations, 10) || 5,
      toolNativeDemotionThreshold: Number.parseFloat(toolNativeDemotionThreshold) || 0.4,
      structuredJsonStrictPromotionThreshold:
        Number.parseFloat(structuredJsonStrictPromotionThreshold) || 0.9,
      structuredJsonMinObservations: Number.parseInt(structuredJsonMinObservations, 10) || 5,
      visionEnableThreshold: Number.parseFloat(visionEnableThreshold) || 0.8,
      observationDecayWindowDays: Number.parseInt(observationDecayWindowDays, 10) || 30,
      responseCompatibilityEnabled,
    },
    memory: {
      embeddingsEnabled,
      factPersistThreshold: Number.parseFloat(factPersistThreshold) || 0.7,
      factInjectThreshold: Number.parseFloat(factInjectThreshold) || 0.6,
      maxInjectedFacts: Number.parseInt(maxInjectedFacts, 10) || 10,
      injectionTokenBudget: Number.parseInt(injectionTokenBudget, 10) || 1024,
      ...((noteLength || baselineDraft?.noteLength) ? { noteLength: Number.parseInt(noteLength, 10) } : {}),
      ...((noteCategories || baselineDraft?.noteCategories) ? { noteCategories } : {}),
      ...Object.fromEntries(compactionFields.map(([key]) => [key, Number(compaction[key])])),
      embeddingModelId: embeddingModelId.trim() || null,
      ...(documentConsent !== (baselineDraft?.documentConsent ?? '')
        ? { organizationEmbeddingConsent: documentConsent || null } : {}),
      sessionCompactionModelId: sessionCompactionModelId.trim() || null,
    },
  });

  const load = async () => {
    setLoading(true);
    try {
      const response = await settingsAdmin.getAdvancedSettings();
      applyAdvancedSettings({
        ...response.data,
        personaDefinitions: normalizePersonaDefinitions(response.data.personaDefinitions),
        providerTypeCatalog: normalizeProviderCatalog(response.data.providerTypeCatalog ?? []),
      });
    } catch (err) {
      setResult({ success: false, message: apiError(err) });
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    void load();
  }, []);

  const save = async () => {
    if (!hasUnsavedChanges) {
      return;
    }

    setSaving(true);
    setResult(null);
    try {
      const payload = buildPayload();
      const { runtimeGrounding, ...system } = payload.system;
      void runtimeGrounding;
      const response = await settingsAdmin.saveAdvancedSettings({ ...payload, system: baselineDraft && (locale !== baselineDraft.locale || timeZone !== baselineDraft.timeZone) ? payload.system : system });
      applyAdvancedSettings({
        ...response.data,
        personaDefinitions: normalizePersonaDefinitions(response.data.personaDefinitions),
        providerTypeCatalog: normalizeProviderCatalog(response.data.providerTypeCatalog ?? []),
      });
      setResult({ success: true, message: 'Advanced settings saved.' });
    } catch (err) {
      setResult({ success: false, message: apiError(err) });
    } finally {
      setSaving(false);
    }
  };

  const resetNoteLimits = async () => {
    try {
      const response = await settingsAdmin.getMemoryNoteDefaults();
      setNoteLength(String(response.data.defaults.noteLength));
      setNoteCategories(response.data.defaults.noteCategories);
      setMaxInjectedFacts(String(response.data.defaults.maxInjectedFacts));
      setInjectionTokenBudget(String(response.data.defaults.injectionTokenBudget));
      setResult({ success: true, message: 'Default note limits restored. Save to apply.' });
    } catch (error) { setResult({ success: false, message: apiError(error) }); }
  };

  const resetChanges = () => {
    if (!baselineDraft) {
      return;
    }

    applyDraft(baselineDraft);
    setHelperSetup(savedHelperSetup);
    setResult(null);
  };

  const statusItems = useMemo(
    () => [
      {
        title: 'Global Status',
        value: hasUnsavedChanges ? 'Unsaved changes pending' : 'All changes saved',
      },
      { title: 'Recent Activity', value: result?.message ?? 'No changes yet' },
      {
        title: 'Raw Message Capture',
        value: captureMessageContent ? 'Enabled' : 'Disabled',
      },
      {
        title: 'Workspace Location',
        value: kautukaSettings?.workspace?.baseRoot ?? 'Using runtime default',
      },
      {
        title: 'Provider Path Fallback',
        value: responseCompatibilityEnabled ? 'Enabled' : 'Disabled',
      },
      {
        title: 'Provider Catalog',
        value: `${providerTypeCatalog.length} built-in definitions`,
      },
      {
        title: 'Memory Injection Budget',
        value: `${injectionTokenBudget} tokens`,
      },
      {
        title: 'Compaction Model',
        value: sessionCompactionModelId.trim() || 'Helper’s assigned model',
      },
    ],
    [
      captureMessageContent,
      kautukaSettings?.workspace?.baseRoot,
      hasUnsavedChanges,
      injectionTokenBudget,
      providerTypeCatalog.length,
      responseCompatibilityEnabled,
      result?.message,
      noteLength,
      noteCategories,
      embeddingModelId, documentConsent,
      sessionCompactionModelId,
    ]
  );

  return {
    loading,
    saving,
    result,
    captureMessageContent,
    logLevel,
    releaseChannel,
    locale,
    timeZone,
    modelTimeoutSeconds,
    maxRunDurationSeconds,
    hitlExpirySeconds,
    hitlExpiryAction,
    allowMultipleToolCalls,
    allowConcurrentInvocation,
    maxParallelTools,
    malformedToolCallRetries,
    sandboxImage,
    sandboxCpus,
    sandboxMemory,
    sandboxTimeout,
    sandboxEnvironment,
    documentIngestionEnabled,
    internalParserConnectorId,
    internalParserToolName,
    parserTimeoutSeconds,
    parseRequiredExtensions,
    pdfImageFallbackEnabled,
    visionRouteAllowed,
    personaCategories,
    personaStyles,
    personaTones,
    personaVerbosityLevels,
    providerTypeCatalog,
    toolMinObservations,
    toolNativeDemotionThreshold,
    structuredJsonStrictPromotionThreshold,
    structuredJsonMinObservations,
    visionEnableThreshold,
    observationDecayWindowDays,
    responseCompatibilityEnabled,
    embeddingsEnabled,
    factPersistThreshold,
    factInjectThreshold,
    maxInjectedFacts,
    injectionTokenBudget,
    compaction,
    embeddingModelId, documentConsent,
    savedDocumentConsent: baselineDraft?.documentConsent ?? '',
    sessionCompactionModelId,
    systemSettings,
    kautukaSettings,
    statusItems,
    dirtyTabs,
    dirtyTabCount,
    hasUnsavedChanges,
    setCaptureMessageContent,
    setLogLevel,
    setReleaseChannel,
    setLocale,
    setTimeZone,
    setModelTimeoutSeconds,
    setMaxRunDurationSeconds,
    setHitlExpirySeconds,
    setHitlExpiryAction,
    setAllowMultipleToolCalls,
    setAllowConcurrentInvocation,
    setMaxParallelTools,
    setMalformedToolCallRetries,
    setSandboxImage,
    setSandboxCpus,
    setSandboxMemory,
    setSandboxTimeout,
    setSandboxEnvironment,
    setDocumentIngestionEnabled,
    setInternalParserConnectorId,
    setInternalParserToolName,
    setParserTimeoutSeconds,
    setParseRequiredExtensions,
    setPdfImageFallbackEnabled,
    setVisionRouteAllowed,
    setPersonaCategories,
    setPersonaStyles,
    setPersonaTones,
    setPersonaVerbosityLevels,
    setProviderTypeCatalog,
    setToolMinObservations,
    setToolNativeDemotionThreshold,
    setStructuredJsonStrictPromotionThreshold,
    setStructuredJsonMinObservations,
    setVisionEnableThreshold,
    setObservationDecayWindowDays,
    setResponseCompatibilityEnabled,
    setEmbeddingsEnabled,
    setFactPersistThreshold,
    setFactInjectThreshold,
    setMaxInjectedFacts,
    setInjectionTokenBudget,
    setCompaction,
    setEmbeddingModelId, setDocumentConsent,
    setSessionCompactionModelId,
    save,
    noteLength,
    noteCategories,
    setNoteLength,
    setNoteCategories,
    helperSetup,
    setHelperSetup: (setup: HelperSetupSettings | null) => { setHelperSetup(setup); setResult(null); },
    resetNoteLimits,
    resetChanges,
  };
}


function parseSandboxEnvironment(value: string): Record<string, string> {
  const entries = new Map<string, string>();
  for (const line of value.split(/\r?\n/)) {
    if (!line.trim()) continue;
    const separator = line.indexOf('=');
    if (separator <= 0) throw new Error('Use NAME=value, with one sandbox setting per line.');
    entries.set(line.slice(0, separator), line.slice(separator + 1));
  }
  return Object.fromEntries(entries);
}
