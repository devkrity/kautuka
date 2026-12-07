# Credential injection for existing CLIs

## Owner outcome

An owner lets a helper use a paid service through an existing CLI while keeping the reusable provider key outside the CLI and its sandbox. The CLI still reads its expected API-key environment variable and calls the ordinary provider URL. A placeholder occupies the variable. Network permission and permission to use the account remain separate owner decisions.

## Why investigate

On main at 61c87f3, SkillAgentToolProvider.ResolveSkillEnvAsync resolves eligible environment keys, excluding held secrets. PodmanContainerTool has execution paths that deliver environment values through an env file. Once a script receives a real provider key, it can read it and may accidentally include it in tool output or diagnostics. Removing the file after execution cannot revoke a copy. Protected delivery would still let every process sharing an authorized workload exercise its grant. Provider permissions, quotas, approval rules and revocation therefore still matter.

## First source finding

NAC resolves the workload from its registry. In EnvoyAuthorizationService.cs the successful workload response currently adds the chosen upstream cluster to dynamic metadata. The workload listener in envoy.static.yaml.tmpl consumes that value for TCP routing. The response does not currently hand a credential binding to an HTTP request filter. Selective TLS termination and the trusted handoff into a per-request check are the new work. Traffic outside enrolled workloads and origins should retain its existing TLS path.

## Decision experiment

Choose a CLI used by a real skill and confirm that it currently requires raw-key delivery. Record the unchanged invocation, its normal URL, the credential header it produces, and its CA trust behavior. Use a controlled TLS upstream with distinct synthetic keys for two owners. Exercise two API calls per owner with the same connection settings, including reused connections. Verify the correct upstream identity, and verify that a missing grant, mismatched origin, or revoked grant prevents credential use. Check ordinary tool output, container environment, proxy logs and approval records for the synthetic keys.

Proceed only if this removes a demonstrated exposure for an existing CLI without an owner-managed proxy, custom CLI build, or per-endpoint adapter. If the intended CLI already keeps its key in Gateway, select a genuine raw-key workflow before investing in interception. If the client requires certificate pinning or signs requests locally, document the incompatibility and reconsider the scope.

## Priority relative to existing isolation

Start by inventorying real credentialed skills and connectors and their effective execution context, including new, imported and upgraded attachments. Cross-tool access in a deliberately shared workspace is a different risk from an individual isolated tool receiving its own reusable provider key. Check whether existing placement, credential binding, network policy and provider-side scopes already meet the owner's needs. Investigate injection further only for an actual workflow where the owner needs to authorize a tool to use an account while withholding the reusable key from that tool itself. Otherwise defer it. The Settings editor uses OwnContext when a skill has no selected context, while the backend attachment initializer names AgentSandbox. Verify the creation paths before claiming all sharing requires an explicit owner choice.

## Findings on main at 61c87f3

| Workflow | Effective boundary | Credential consequence |
| --- | --- | --- |
| Attach a new skill in Settings or through the normal settings API | Defaults to OwnContext. Its workspace identity includes the user, agent and skill. An explicitly shared attachment runs in the agent workspace. | A skill can receive the eligible credential values declared for it. Its own script can read those values even in OwnContext. |
| Load a credentialed MCP connector | Gateway rejects AgentContext at configuration and invocation. On load it migrates old shared bindings to an isolated context and queues an owner notice. | This prevents ordinary shared placement for connectors whose credential requirements are known to Gateway. |
| Use brokered Gmail or Microsoft 365 mail | Gateway obtains an access token and passes it to the isolated connector process. The mail client sends it as a bearer token. | The connector can read its own access token. The brokered handoff removes refresh credentials from the connector environment. |

The Settings reader has one inconsistent fallback. In src/frontend/web/src/features/skills/schemas/skillSchema.ts both the schema and normalizeAgentSkillAttachments select AgentContext for absent context (the normalizer also does this for invalid input). The normal API emits an explicit context. Align the reader with the isolated creation default and cover incomplete records before claiming every shared placement requires an explicit choice.

The shipped mail connectors establish a concrete case of a credential entering an isolated tool. They use scoped OAuth access tokens. The investigation did not identify a shipped third-party CLI requiring a long-lived static key, or evidence that a sibling workload received a mail token. Defer general TLS interception. Revisit an opt-in for a specific unchanged CLI when an owner needs to withhold a reusable provider key from that CLI itself. NAC workload identity can be reused for that decision.

### Verification

The skill Settings UI suite passed 7 tests. The skill endpoint, tooling fingerprint, skill provider, desired-state publication and two mail connector suites passed 192 .NET tests in total. One additional Podman test skipped because the local base image was unavailable. The mail suites use fixtures. Source tracing and these tests establish the intended handoff, with live appliance isolation and provider traffic outside this run.
