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
