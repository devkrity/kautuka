import { lazy, Suspense, useEffect, useState } from 'react';
import { PageState } from '@/components/layout/PageState';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Select } from '@/components/ui/select';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/tabs';
import { compactionFields, useAdvancedTab } from '../hooks/useAdvancedTab';
import { MALFORMED_TOOL_CALL_RETRIES_CAP } from '../utils/settingsUtils';
import { ObservabilitySection } from './ObservabilitySection';
import { PersonaDefinitionsSection } from './PersonaDefinitionsSection';
import { Banner } from './SettingsShared';
import { WorkspaceAndSandboxSection } from './WorkspaceAndSandboxSection';
import { PackageCacheStatsSection } from './PackageCacheStatsSection';
import { AuthenticationBrokerSection } from './AuthenticationBrokerSection';
import { NetworkAccessLimitsSection } from './NetworkAccessLimitsSection';
import { ChannelPublicAddressSection } from './ChannelPublicAddressSection';
import { ChannelSettingsSection } from './ChannelSettingsSection';

const NotePresentationSection = lazy(() => import('./NotePresentationSection').then(module => ({ default: module.NotePresentationSection })));
const HelperSetupSection = lazy(() => import('./HelperSetupSection').then(module => ({ default: module.HelperSetupSection })));

const advancedSections = [
  ['workspace', 'Workspace'], ['document-ingestion', 'Reading files'], ['updates', 'Updates'],
  ['helper-instructions', 'Helper instructions'], ['runtime', 'Tasks and approvals'], ['observability', 'Logging'],
  ['persona', 'Personality'], ['provider-catalog', 'Provider Catalog'], ['provider-path', 'Model compatibility'],
  ['memory', 'Memory'], ['authentication', 'Authentication'], ['network-access', 'Network access'],
];

const structuredJsonStrictPromotionThresholdLabel = 'Structured JSON strict promotion threshold';
const structuredJsonStrictPromotionThresholdId = 'structured-json-strict-promotion-threshold';
const structuredJsonMinObservationsLabel = 'Structured JSON min observations';
const structuredJsonMinObservationsId = 'structured-json-min-observations';
const responseCompatibilityLabel = 'Adapt model responses';
const responseCompatibilityId = 'response-compatibility-enabled';

export function AdvancedTab({ initialSection = 'workspace' }: { initialSection?: 'workspace' | 'network-access' }) {
  const [activeSection, setActiveSection] = useState<string>(initialSection);
  useEffect(() => setActiveSection(initialSection), [initialSection]);
  const {
    loading,
    saving,
    result,
    captureMessageContent,
    logLevel,
    releaseChannel,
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
    setPersonaCategories,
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
    injectionTokenBudget: memoryInjectionBudget,
    compaction,
    sessionCompactionModelId,
    systemSettings,
    kautukaSettings,
    dirtyTabs,
    dirtyTabCount,
    hasUnsavedChanges,
    setCaptureMessageContent,
    setLogLevel,
    setReleaseChannel,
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
    setInjectionTokenBudget: setMemoryInjectionBudget,
    setCompaction,
    setSessionCompactionModelId,
    save,
    noteLength,
    noteCategories,
    setNoteLength,
    setNoteCategories,
    helperSetup,
    setHelperSetup,
    resetNoteLimits,
    resetChanges,
  } = useAdvancedTab();

  const runAsync = (action: () => Promise<unknown>) => {
    action().catch((error) => {
      console.error('Advanced settings action failed:', error);
    });
  };

  return (
    <div className="space-y-4">
      {result && <Banner success={result.success} message={result.message} />}

      {loading ? (
        <PageState message="Loading advanced system settings..." minHeightClassName="min-h-36" />
      ) : (
        <>
          <div className="sticky top-0 z-10 rounded-lg border border-border bg-background/95 p-3 backdrop-blur supports-[backdrop-filter]:bg-background/80">
            <div className="flex flex-col gap-3 md:flex-row md:items-center md:justify-between">
              <div>
                <div className="text-sm font-medium">Advanced Settings</div>
                <p className="text-xs text-muted-foreground">
                  {hasUnsavedChanges
                    ? `You have unsaved changes in ${dirtyTabCount} section${dirtyTabCount === 1 ? '' : 's'}.`
                    : 'No unsaved changes.'}
                </p>
              </div>
              <div className="flex gap-2">
                <Button
                  variant="outline"
                  onClick={() => runAsync(async () => resetChanges())}
                  disabled={!hasUnsavedChanges || saving}
                >
                  Discard Changes
                </Button>
                <Button onClick={() => runAsync(save)} disabled={!hasUnsavedChanges || saving}>
                  {saving ? 'Saving...' : 'Save All Changes'}
                </Button>
              </div>
            </div>
          </div>

          <Tabs key={initialSection} value={activeSection} onValueChange={setActiveSection} className="mt-1">
            <div className="mb-4 space-y-1 md:hidden"><label htmlFor="advanced-section" className="block text-sm font-medium">Settings section</label><select id="advanced-section" className="input w-full" value={activeSection} onChange={event => setActiveSection(event.target.value)}>{advancedSections.map(([key, label]) => <option key={key} value={key}>{label}{key in dirtyTabs && dirtyTabs[key as keyof typeof dirtyTabs] ? ' · unsaved' : ''}</option>)}</select></div>
            <TabsList className="mb-4 hidden h-auto w-full flex-wrap md:flex justify-start gap-1 rounded-xl border border-border/70 bg-muted/40 p-1">
              <TabsTrigger
                className="rounded-lg border border-transparent px-3 py-2 text-sm data-[state=active]:border-border data-[state=active]:bg-card data-[state=active]:text-foreground"
                value="workspace"
              >
                <TabLabel label="Workspace" dirty={dirtyTabs.workspace} />
              </TabsTrigger>
              <TabsTrigger
                className="rounded-lg border border-transparent px-3 py-2 text-sm data-[state=active]:border-border data-[state=active]:bg-card data-[state=active]:text-foreground"
                value="document-ingestion"
              >
                <TabLabel label="Reading files" dirty={dirtyTabs['document-ingestion']} />
              </TabsTrigger>
              <TabsTrigger
                className="rounded-lg border border-transparent px-3 py-2 text-sm data-[state=active]:border-border data-[state=active]:bg-card data-[state=active]:text-foreground"
                value="updates"
              >
                <TabLabel label="Updates" dirty={dirtyTabs.updates} />
              </TabsTrigger>
              <TabsTrigger className="rounded-lg px-3 py-2 text-sm" value="helper-instructions">
                <TabLabel label="Helper instructions" dirty={dirtyTabs['helper-instructions']} />
              </TabsTrigger>
              <TabsTrigger
                className="rounded-lg border border-transparent px-3 py-2 text-sm data-[state=active]:border-border data-[state=active]:bg-card data-[state=active]:text-foreground"
                value="runtime"
              >
                <TabLabel label="Tasks and approvals" dirty={dirtyTabs.runtime} />
              </TabsTrigger>
              <TabsTrigger
                className="rounded-lg border border-transparent px-3 py-2 text-sm data-[state=active]:border-border data-[state=active]:bg-card data-[state=active]:text-foreground"
                value="observability"
              >
                <TabLabel label="Logging" dirty={dirtyTabs.observability} />
              </TabsTrigger>
              <TabsTrigger
                className="rounded-lg border border-transparent px-3 py-2 text-sm data-[state=active]:border-border data-[state=active]:bg-card data-[state=active]:text-foreground"
                value="persona"
              >
                <TabLabel label="Personality" dirty={dirtyTabs.persona} />
              </TabsTrigger>
              <TabsTrigger
                className="rounded-lg border border-transparent px-3 py-2 text-sm data-[state=active]:border-border data-[state=active]:bg-card data-[state=active]:text-foreground"
                value="provider-catalog"
              >
                <TabLabel label="Provider Catalog" dirty={dirtyTabs['provider-catalog']} />
              </TabsTrigger>
              <TabsTrigger
                className="rounded-lg border border-transparent px-3 py-2 text-sm data-[state=active]:border-border data-[state=active]:bg-card data-[state=active]:text-foreground"
                value="provider-path"
              >
                <TabLabel label="Model compatibility" dirty={dirtyTabs['provider-path']} />
              </TabsTrigger>
              <TabsTrigger
                className="rounded-lg border border-transparent px-3 py-2 text-sm data-[state=active]:border-border data-[state=active]:bg-card data-[state=active]:text-foreground"
                value="memory"
              >
                <TabLabel label="Memory" dirty={dirtyTabs.memory} />
              </TabsTrigger>
              <TabsTrigger className="rounded-lg border border-transparent px-3 py-2 text-sm data-[state=active]:border-border data-[state=active]:bg-card data-[state=active]:text-foreground" value="authentication">
                Authentication
              </TabsTrigger>
              <TabsTrigger className="rounded-lg border border-transparent px-3 py-2 text-sm data-[state=active]:border-border data-[state=active]:bg-card data-[state=active]:text-foreground" value="network-access">
                Network access
              </TabsTrigger>
            </TabsList>

            <TabsContent value="authentication" className="space-y-4">
              <AuthenticationBrokerSection />
            </TabsContent>
            <TabsContent value="network-access" className="space-y-4">
              <NetworkAccessLimitsSection />
              <ChannelPublicAddressSection />
              <ChannelSettingsSection />
            </TabsContent>

            <TabsContent value="workspace" className="space-y-4">
              <WorkspaceAndSandboxSection
                kautukaSettings={kautukaSettings}
                sandboxImage={sandboxImage}
                sandboxCpus={sandboxCpus}
                sandboxMemory={sandboxMemory}
                sandboxTimeout={sandboxTimeout}
                sandboxEnvironment={sandboxEnvironment}
                documentIngestionEnabled={documentIngestionEnabled}
                internalParserConnectorId={internalParserConnectorId}
                internalParserToolName={internalParserToolName}
                parserTimeoutSeconds={parserTimeoutSeconds}
                parseRequiredExtensions={parseRequiredExtensions}
                pdfImageFallbackEnabled={pdfImageFallbackEnabled}
                visionRouteAllowed={visionRouteAllowed}
                onSandboxImageChange={setSandboxImage}
                onSandboxCpusChange={setSandboxCpus}
                onSandboxMemoryChange={setSandboxMemory}
                onSandboxTimeoutChange={setSandboxTimeout}
                onSandboxEnvironmentChange={setSandboxEnvironment}
                onDocumentIngestionEnabledChange={setDocumentIngestionEnabled}
                onInternalParserConnectorIdChange={setInternalParserConnectorId}
                onInternalParserToolNameChange={setInternalParserToolName}
                onParserTimeoutSecondsChange={setParserTimeoutSeconds}
                onParseRequiredExtensionsChange={setParseRequiredExtensions}
                onPdfImageFallbackEnabledChange={setPdfImageFallbackEnabled}
                onVisionRouteAllowedChange={setVisionRouteAllowed}
                hideDocumentIngestion
              />
              <PackageCacheStatsSection />
            </TabsContent>

            <TabsContent value="document-ingestion" className="space-y-4">
              <DocumentIngestionTab
                documentIngestionEnabled={documentIngestionEnabled}
                internalParserConnectorId={internalParserConnectorId}
                internalParserToolName={internalParserToolName}
                parserTimeoutSeconds={parserTimeoutSeconds}
                parseRequiredExtensions={parseRequiredExtensions}
                pdfImageFallbackEnabled={pdfImageFallbackEnabled}
                visionRouteAllowed={visionRouteAllowed}
                onDocumentIngestionEnabledChange={setDocumentIngestionEnabled}
                onInternalParserConnectorIdChange={setInternalParserConnectorId}
                onInternalParserToolNameChange={setInternalParserToolName}
                onParserTimeoutSecondsChange={setParserTimeoutSeconds}
                onParseRequiredExtensionsChange={setParseRequiredExtensions}
                onPdfImageFallbackEnabledChange={setPdfImageFallbackEnabled}
                onVisionRouteAllowedChange={setVisionRouteAllowed}
              />
            </TabsContent>

            <TabsContent value="updates" className="space-y-4">
              <div className="rounded border border-border p-4">
                <div className="mb-3 text-sm font-medium">Update channel</div>
                <div className="flex items-end gap-3">
                  <div className="w-56">
                    <label
                      className="mb-1 block text-xs text-muted-foreground"
                      htmlFor="update-track"
                    >
                      Update channel
                    </label>
                    <Select
                      id="update-track"
                      value={releaseChannel}
                      onChange={(event) =>
                        setReleaseChannel(event.target.value === 'preview' ? 'preview' : 'stable')
                      }
                      options={[
                        { value: 'preview', label: 'Preview' },
                        { value: 'stable', label: 'Stable' },
                      ]}
                    />
                    <p className="mt-1 text-xs text-muted-foreground">
                      {releaseChannel === 'preview'
                        ? 'Preview builds are for testing new features early and may have bugs.'
                        : 'Switching tracks never downgrades. Stable waits for a newer stable release.'}
                    </p>
                  </div>
                </div>
              </div>
            </TabsContent>

            <TabsContent value="helper-instructions" className="space-y-4">
              {helperSetup ? <Suspense fallback={<PageState message="Loading helper instructions…" />}><HelperSetupSection setup={helperSetup} onChange={setHelperSetup} disabled={saving} /></Suspense> : <PageState message="Reload Kautuka to load helper instructions." />}
            </TabsContent>
            <TabsContent value="runtime" className="space-y-4">
              <div className="rounded border border-border p-4">
                <div className="mb-3 text-sm font-medium">Run limits</div>
                <div className="grid gap-3 md:grid-cols-2">
                  <Field label="Time to wait for a model reply (seconds)" id="runtime-model-timeout-seconds">
                    <Input
                      id="runtime-model-timeout-seconds"
                      type="number"
                      min={1}
                      value={modelTimeoutSeconds}
                      onChange={(event) => setModelTimeoutSeconds(event.target.value)}
                    />
                  </Field>
                  <Field label="Maximum time for a task (seconds)" id="runtime-max-run-duration-seconds">
                    <Input
                      id="runtime-max-run-duration-seconds"
                      type="number"
                      min={0}
                      value={maxRunDurationSeconds}
                      onChange={(event) => setMaxRunDurationSeconds(event.target.value)}
                    />
                  </Field>
                  <Field label="How long an approval can wait (seconds)" id="runtime-hitl-expiry-seconds">
                    <Input
                      id="runtime-hitl-expiry-seconds"
                      type="number"
                      min={0}
                      value={hitlExpirySeconds}
                      onChange={(event) => setHitlExpirySeconds(event.target.value)}
                    />
                  </Field>
                  <Field label="When an approval expires" id="runtime-hitl-expiry-action">
                    <Select
                      id="runtime-hitl-expiry-action"
                      value={hitlExpiryAction}
                      onChange={(event) => {
                        const next = event.target.value;
                        setHitlExpiryAction(next === 'inform' || next === 'retry' ? next : 'abort');
                      }}
                      options={[
                        { value: 'abort', label: 'Stop the task' },
                        { value: 'inform', label: 'Tell the helper it expired' },
                        { value: 'retry', label: 'Ask once more' },
                      ]}
                    />
                  </Field>
                </div>
                <p className="mt-2 text-xs text-muted-foreground">
                  A model connection can have its own timeout. Set task time to 0 for no time limit,
                  or approval wait to 0 to wait without an expiry. An expired approval is not a refusal:
                  choose whether to stop the task, tell the helper it expired, or ask once more.
                </p>
              </div>
              <div className="rounded border border-border p-4">
                <div className="mb-3 text-sm font-medium">Using tools</div>
                <div className="grid gap-3 md:grid-cols-2">
                  <div className="rounded border border-border/70 p-3">
                    <label
                      className="flex items-center gap-2 text-sm font-medium"
                      htmlFor="runtime-allow-multiple-tool-calls"
                    >
                      <input
                        id="runtime-allow-multiple-tool-calls"
                        type="checkbox"
                        checked={allowMultipleToolCalls}
                        onChange={(event) => setAllowMultipleToolCalls(event.target.checked)}
                      />
                      Allow several tool requests in a reply
                    </label>
                    <p className="mt-2 text-xs text-muted-foreground">
                      A helper can ask to use more than one tool in a single reply.
                    </p>
                  </div>
                  <div className="rounded border border-border/70 p-3">
                    <label
                      className="flex items-center gap-2 text-sm font-medium"
                      htmlFor="runtime-allow-concurrent-invocation"
                    >
                      <input
                        id="runtime-allow-concurrent-invocation"
                        type="checkbox"
                        checked={allowConcurrentInvocation}
                        disabled={!allowMultipleToolCalls}
                        onChange={(event) => setAllowConcurrentInvocation(event.target.checked)}
                      />
                      Let tools run at the same time
                    </label>
                    <p className="mt-2 text-xs text-muted-foreground">
                      Turn this off when one action needs to finish before another starts.
                    </p>
                  </div>
                  <Field label="Most tools running at once" id="runtime-max-parallel-tools">
                    <Input
                      id="runtime-max-parallel-tools"
                      type="number"
                      min={0}
                      max={64}
                      disabled={!allowMultipleToolCalls || !allowConcurrentInvocation}
                      value={maxParallelTools}
                      onChange={(event) => setMaxParallelTools(event.target.value)}
                    />
                  </Field>
                </div>
                <p className="mt-2 text-xs text-muted-foreground">
                  Use 0 for no limit or 1 for one tool at a time. This limit applies to each helper’s
                  task and does not count time waiting for approval. A helper can use its own limit
                  in its Runtime settings. The highest supported limit is 64.
                </p>
                <div className="mt-3">
                  <Field label="Retries for unreadable tool arguments" id="runtime-malformed-tool-call-retries">
                    <Input
                      id="runtime-malformed-tool-call-retries"
                      type="number"
                      min={0}
                      max={MALFORMED_TOOL_CALL_RETRIES_CAP}
                      value={malformedToolCallRetries}
                      onChange={(event) => setMalformedToolCallRetries(event.target.value)}
                    />
                  </Field>
                  <p className="mt-2 text-xs text-muted-foreground">
                    Use 0 to turn off automatic retries.
                  </p>
                </div>
              </div>
            </TabsContent>

            <TabsContent value="observability" className="space-y-4">
              <ObservabilitySection
                captureMessageContent={captureMessageContent}
                logLevel={logLevel}
                observabilityIncludeBinaryContent={Boolean(
                  systemSettings?.observability?.includeBinaryContent
                )}
                effectiveLogLevel={systemSettings?.logLevel ?? logLevel}
                onCaptureMessageContentChange={setCaptureMessageContent}
                onLogLevelChange={setLogLevel}
                showSaveAction={false}
              />
            </TabsContent>

            <TabsContent value="persona" className="space-y-4">
              <PersonaDefinitionsSection
                categories={personaCategories}
                onCategoriesChange={setPersonaCategories}
                styles={personaStyles}
                tones={personaTones}
                verbosityLevels={personaVerbosityLevels}
                onStylesChange={setPersonaStyles}
                onTonesChange={setPersonaTones}
                onVerbosityLevelsChange={setPersonaVerbosityLevels}
                showSaveAction={false}
              />
            </TabsContent>

            <TabsContent value="provider-catalog" className="space-y-4">
              <ProviderCatalogTab
                providerTypeCatalog={providerTypeCatalog}
                onChange={setProviderTypeCatalog}
              />
            </TabsContent>

            <TabsContent value="provider-path" className="space-y-4">
              <div className="rounded border border-border p-4">
                <div className="mb-3 text-sm font-medium">Provider Path Policy</div>
                <div className="grid gap-3 md:grid-cols-2 xl:grid-cols-4">
                  <Field label="Tool failures before showing model advice" id="tool-min-observations">
                    <Input
                      id="tool-min-observations"
                      type="number"
                      min={1}
                      value={toolMinObservations}
                      onChange={(e) => setToolMinObservations(e.target.value)}
                    />
                  </Field>
                  <Field label="Warn when tool success rate is below" id="tool-native-demotion-threshold">
                    <Input
                      id="tool-native-demotion-threshold"
                      type="number"
                      min={0}
                      max={1}
                      step="0.01"
                      value={toolNativeDemotionThreshold}
                      onChange={(e) => setToolNativeDemotionThreshold(e.target.value)}
                    />
                  </Field>
                  <Field
                    label={structuredJsonStrictPromotionThresholdLabel}
                    id={structuredJsonStrictPromotionThresholdId}
                  >
                    <Input
                      id={structuredJsonStrictPromotionThresholdId}
                      type="number"
                      min={0}
                      max={1}
                      step="0.01"
                      value={structuredJsonStrictPromotionThreshold}
                      onChange={(e) => setStructuredJsonStrictPromotionThreshold(e.target.value)}
                    />
                  </Field>
                  <Field
                    label={structuredJsonMinObservationsLabel}
                    id={structuredJsonMinObservationsId}
                  >
                    <Input
                      id={structuredJsonMinObservationsId}
                      type="number"
                      min={1}
                      value={structuredJsonMinObservations}
                      onChange={(e) => setStructuredJsonMinObservations(e.target.value)}
                    />
                  </Field>
                  <Field label="Vision enable threshold" id="vision-enable-threshold">
                    <Input
                      id="vision-enable-threshold"
                      type="number"
                      min={0}
                      max={1}
                      step="0.01"
                      value={visionEnableThreshold}
                      onChange={(e) => setVisionEnableThreshold(e.target.value)}
                    />
                  </Field>
                  <Field label="Observation decay window days" id="observation-decay-window-days">
                    <Input
                      id="observation-decay-window-days"
                      type="number"
                      min={1}
                      value={observationDecayWindowDays}
                      onChange={(e) => setObservationDecayWindowDays(e.target.value)}
                    />
                  </Field>
                  <div className="rounded border border-border/70 p-3">
                    <label
                      className="flex items-center gap-2 text-sm font-medium"
                      htmlFor={responseCompatibilityId}
                    >
                      <input
                        id={responseCompatibilityId}
                        type="checkbox"
                        checked={responseCompatibilityEnabled}
                        onChange={(e) => setResponseCompatibilityEnabled(e.target.checked)}
                      />
                      {responseCompatibilityLabel}
                    </label>
                    <p className="mt-2 text-xs text-muted-foreground">
                      Controls structured output, image compatibility and reasoning handling. Tools always use native tool calling.
                    </p>
                  </div>
                </div>
              </div>
            </TabsContent>

            <TabsContent value="memory" className="space-y-4">
              <Suspense fallback={<PageState message="Loading note settings…" />}><NotePresentationSection noteLength={noteLength} noteCategories={noteCategories} onLengthChange={setNoteLength} onCategoriesChange={setNoteCategories} maximumNotes={maxInjectedFacts} tokenBudget={memoryInjectionBudget} onMaximumChange={setMaxInjectedFacts} onBudgetChange={setMemoryInjectionBudget} onRestore={() => void resetNoteLimits()} /></Suspense>
              <details className="rounded border border-border p-4">
                <summary className="cursor-pointer text-sm font-medium">Advanced memory processing</summary>
                <div className="mt-4 grid gap-3 md:grid-cols-2 xl:grid-cols-4">
                  <div className="rounded border border-border/70 p-3 md:col-span-2 xl:col-span-4">
                    <label
                      className="flex items-center gap-2 text-sm font-medium"
                      htmlFor="embeddings-enabled"
                    >
                      <input
                        id="embeddings-enabled"
                        type="checkbox"
                        checked={embeddingsEnabled}
                        onChange={(e) => setEmbeddingsEnabled(e.target.checked)}
                      />
                      Experimental embeddings
                    </label>
                    <p className="mt-2 text-xs text-muted-foreground">
                      When turned on, saved memory facts also get background vector embeddings for
                      experimental retrieval features. Turning this off still keeps normal fact
                      extraction and storage working.
                    </p>
                  </div>
                  <Field label="Fact persist threshold" id="fact-persist-threshold">
                    <Input
                      id="fact-persist-threshold"
                      type="number"
                      min={0}
                      max={1}
                      step="0.01"
                      value={factPersistThreshold}
                      onChange={(e) => setFactPersistThreshold(e.target.value)}
                    />
                  </Field>
                  <Field label="Fact inject threshold" id="fact-inject-threshold">
                    <Input
                      id="fact-inject-threshold"
                      type="number"
                      min={0}
                      max={1}
                      step="0.01"
                      value={factInjectThreshold}
                      onChange={(e) => setFactInjectThreshold(e.target.value)}
                    />
                  </Field>
                  {compactionFields.map(([key, label]) => (
                    <Field key={key} label={label} id={key}>
                      <Input id={key} type="number" min={1} value={compaction[key] ?? ''} onChange={(event) => {
                        const value = event.target.value;
                        setCompaction(current => ({ ...current, [key]: value }));
                      }} />
                    </Field>
                  ))}
                  <Field label="Session compaction model" id="session-compaction-model-id">
                    <Input
                      id="session-compaction-model-id"
                      value={sessionCompactionModelId}
                      onChange={(e) => setSessionCompactionModelId(e.target.value)}
                      placeholder="Use the helper’s assigned model"
                    />
                  </Field>
                </div>
              </details>
            </TabsContent>
          </Tabs>

        </>
      )}
    </div>
  );
}

function ProviderCatalogTab(props: {
  providerTypeCatalog: Array<{
    type: string;
    friendlyName: string;
    defaultBaseUrl?: string | null;
    defaultHttpTimeoutSeconds?: number | null;
    requiresApiKey: boolean;
    requiresBaseUrl: boolean;
    supportsHttpTimeoutSeconds: boolean;
    isBuiltIn: boolean;
    seedVersion: number;
  }>;
  onChange(
    next: Array<{
      type: string;
      friendlyName: string;
      defaultBaseUrl?: string | null;
      defaultHttpTimeoutSeconds?: number | null;
      requiresApiKey: boolean;
      requiresBaseUrl: boolean;
      supportsHttpTimeoutSeconds: boolean;
      isBuiltIn: boolean;
      seedVersion: number;
    }>
  ): void;
}) {
  const updateEntry = (
    type: string,
    patch: Partial<{
      friendlyName: string;
      defaultBaseUrl?: string | null;
      defaultHttpTimeoutSeconds?: number | null;
    }>
  ) => {
    props.onChange(
      props.providerTypeCatalog.map((entry) =>
        entry.type === type
          ? {
              ...entry,
              ...patch,
            }
          : entry
      )
    );
  };

  return (
    <div className="rounded border border-border p-4">
      <div className="mb-3 text-sm font-medium">Provider Catalog Defaults</div>
      <p className="mb-4 text-xs text-muted-foreground">
        These defaults only affect providers created after the next save. Existing saved providers
        keep their own instance settings.
      </p>
      <div className="space-y-4">
        {props.providerTypeCatalog.map((entry) => (
          <div key={entry.type} className="rounded border border-border/70 p-4">
            <div className="mb-3 flex flex-wrap items-center gap-2">
              <div className="text-sm font-medium">{entry.type}</div>
              <span className="rounded border border-border px-2 py-0.5 text-[11px] text-muted-foreground">
                {entry.isBuiltIn ? 'built-in' : 'custom'}
              </span>
              <span className="rounded border border-border px-2 py-0.5 text-[11px] text-muted-foreground">
                seed v{entry.seedVersion}
              </span>
            </div>
            <div className="grid gap-3 md:grid-cols-3">
              <Field label="Friendly name" id={`provider-catalog-name-${entry.type}`}>
                <Input
                  id={`provider-catalog-name-${entry.type}`}
                  value={entry.friendlyName}
                  onChange={(event) =>
                    updateEntry(entry.type, { friendlyName: event.target.value })
                  }
                />
              </Field>
              <Field label="Default base URL" id={`provider-catalog-base-url-${entry.type}`}>
                <Input
                  id={`provider-catalog-base-url-${entry.type}`}
                  value={entry.defaultBaseUrl ?? ''}
                  onChange={(event) =>
                    updateEntry(entry.type, {
                      defaultBaseUrl: event.target.value.trim() ? event.target.value : null,
                    })
                  }
                  placeholder={
                    entry.requiresBaseUrl
                      ? 'Required default for new providers'
                      : 'Optional default'
                  }
                />
              </Field>
              <Field
                label="Default timeout (seconds)"
                id={`provider-catalog-timeout-${entry.type}`}
              >
                <Input
                  id={`provider-catalog-timeout-${entry.type}`}
                  type="number"
                  min={1}
                  disabled={!entry.supportsHttpTimeoutSeconds}
                  value={entry.defaultHttpTimeoutSeconds ?? ''}
                  onChange={(event) =>
                    updateEntry(entry.type, {
                      defaultHttpTimeoutSeconds: event.target.value.trim()
                        ? Number.parseInt(event.target.value, 10) || null
                        : null,
                    })
                  }
                  placeholder={entry.supportsHttpTimeoutSeconds ? '30' : 'Not supported'}
                />
              </Field>
            </div>
            <p className="mt-3 text-xs text-muted-foreground">
              Requires API key: {entry.requiresApiKey ? 'yes' : 'no'} · Requires base URL:{' '}
              {entry.requiresBaseUrl ? 'yes' : 'no'} · Supports timeout override:{' '}
              {entry.supportsHttpTimeoutSeconds ? 'yes' : 'no'}
            </p>
          </div>
        ))}
      </div>
    </div>
  );
}

function TabLabel(props: { label: string; dirty: boolean }) {
  return (
    <span className="inline-flex items-center gap-1">
      <span>{props.label}</span>
      {props.dirty ? (
        <span aria-label={`${props.label} has unsaved changes`} className="text-attention">
          *
        </span>
      ) : null}
    </span>
  );
}

function Field(props: { label: string; id: string; children: React.ReactNode }) {
  return (
    <div>
      <label className="mb-1 block text-xs text-muted-foreground" htmlFor={props.id}>
        {props.label}
      </label>
      {props.children}
    </div>
  );
}

function DocumentIngestionTab(props: {
  documentIngestionEnabled: boolean;
  internalParserConnectorId: string;
  internalParserToolName: string;
  parserTimeoutSeconds: string;
  parseRequiredExtensions: string;
  pdfImageFallbackEnabled: boolean;
  visionRouteAllowed: boolean;
  onDocumentIngestionEnabledChange(value: boolean): void;
  onInternalParserConnectorIdChange(value: string): void;
  onInternalParserToolNameChange(value: string): void;
  onParserTimeoutSecondsChange(value: string): void;
  onParseRequiredExtensionsChange(value: string): void;
  onPdfImageFallbackEnabledChange(value: boolean): void;
  onVisionRouteAllowedChange(value: boolean): void;
}) {
  return (
    <div className="rounded border border-border p-4">
      <div className="mb-3 text-sm font-medium">Document Ingestion</div>
      <div className="grid gap-3 md:grid-cols-2 xl:grid-cols-4">
        <div className="rounded border border-border/70 p-3 md:col-span-2 xl:col-span-4">
          <label
            className="flex items-center gap-2 text-sm font-medium"
            htmlFor="document-ingestion-enabled"
          >
            <input
              id="document-ingestion-enabled"
              type="checkbox"
              checked={props.documentIngestionEnabled}
              onChange={(event) => props.onDocumentIngestionEnabledChange(event.target.checked)}
            />
            Enable document ingestion
          </label>
          <p className="mt-2 text-xs text-muted-foreground">
            Allows uploaded files to route through the internal parser toolchain before model
            execution.
          </p>
        </div>
        <Field label="Parser connector id" id="internal-parser-connector-id">
          <Input
            id="internal-parser-connector-id"
            value={props.internalParserConnectorId}
            onChange={(event) => props.onInternalParserConnectorIdChange(event.target.value)}
          />
        </Field>
        <Field label="Parser tool name" id="internal-parser-tool-name">
          <Input
            id="internal-parser-tool-name"
            value={props.internalParserToolName}
            onChange={(event) => props.onInternalParserToolNameChange(event.target.value)}
          />
        </Field>
        <Field label="Parser timeout seconds" id="parser-timeout-seconds">
          <Input
            id="parser-timeout-seconds"
            type="number"
            min={1}
            value={props.parserTimeoutSeconds}
            onChange={(event) => props.onParserTimeoutSecondsChange(event.target.value)}
          />
        </Field>
        <Field label="Required extensions" id="parse-required-extensions">
          <Input
            id="parse-required-extensions"
            value={props.parseRequiredExtensions}
            onChange={(event) => props.onParseRequiredExtensionsChange(event.target.value)}
          />
        </Field>
        <div className="rounded border border-border/70 p-3 md:col-span-2 xl:col-span-2">
          <label
            className="flex items-center gap-2 text-sm font-medium"
            htmlFor="pdf-image-fallback-enabled"
          >
            <input
              id="pdf-image-fallback-enabled"
              type="checkbox"
              checked={props.pdfImageFallbackEnabled}
              onChange={(event) => props.onPdfImageFallbackEnabledChange(event.target.checked)}
            />
            PDF image fallback
          </label>
          <p className="mt-2 text-xs text-muted-foreground">
            Falls back to image-based handling when direct PDF parsing is not sufficient.
          </p>
        </div>
        <div className="rounded border border-border/70 p-3 md:col-span-2 xl:col-span-2">
          <label
            className="flex items-center gap-2 text-sm font-medium"
            htmlFor="vision-route-allowed"
          >
            <input
              id="vision-route-allowed"
              type="checkbox"
              checked={props.visionRouteAllowed}
              onChange={(event) => props.onVisionRouteAllowedChange(event.target.checked)}
            />
            Allow vision route
          </label>
          <p className="mt-2 text-xs text-muted-foreground">
            Lets ingestion route compatible files through a vision-capable model path when needed.
          </p>
        </div>
      </div>
    </div>
  );
}
