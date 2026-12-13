# Two users sharing one system helper

On 13 December 2026, two ordinary users signed in to an isolated Gateway TestServer with separate sessions on the same helper. The test fixture set the helper's scope to system in its private SQLite database and Gateway state. The production workspace resolver returned distinct per-user directories under the same helper root.

Both users uploaded different copies of `Guide.docx` through the authenticated session asset API. Each contained its user's unique text marker. Two stdio MCP calls requested the same output name, `Revision.docx`, and replaced “North Pier” with different text. The measured calls overlapped for 383 ms.

| User | Replacement | File downloaded | Output SHA-256 |
| --- | --- | --- | --- |
| Alpha | East Pier | `Revision-68f169fdffc7.docx` | `6c802801c076fe7d58d2564a3c1257b1b22dd22c50dac0f2ef0ace743a790f32` |
| Bravo | West Pier | `Revision-b59a8070017e.docx` | `5ce8ee1c8b2e350831e9c85f3c53056720cd852ee030e2e31edc9d12f9cac982` |

Both owners downloaded their own revision twice with HTTP 200 and identical bytes. The DOCX XML contained only the expected user's marker and location. The other user received HTTP 404 for a revision and 403 for an original attachment. Anonymous revision requests returned 401. Both original attachments still matched their uploaded bytes. Each owner uploaded the downloaded revision again and confirmed the edit with `inspect_document`.

## Independent workspace controls

Eight existing xUnit tests passed twice with no failures or skips. A scoped runner compiled the selected test bodies unchanged against existing Gateway and Manager runtime assemblies from checkout `81644a2`. Unrelated mail and credentials tests were omitted from the temporary compilation.

* [Gateway file endpoints](../../../../src/tests/Kautuka.IntegrationTests/GatewayAgentFileEndpointTests.cs) checked per-user system helper directories, authorized listings and deletion of a same-name attachment without deleting the other user's file.
* [Workspace publication](../../../../src/tests/Kautuka.IntegrationTests/WorkspaceDesiredStatePublicationTests.cs) checked separate mounts for each system helper user, separate instances of a system connector and exclusion of another user's connector bundle.
* [Manager desired state](../../../../src/tests/Kautuka.IntegrationTests/WorkspaceDesiredStateStoreTests.cs) checked duplicate path rejection, per-user lookup on one agent scope, rejection of missing or mismatched identities on that scope and the existing fallback for non-shared workspaces.

## Scope

The DOCX test used package `301d3106b4feb9c89ce41a592b4ce858b67a85b5140dd53288dca6785325a943`. It called the extracted connector directly in two local MCP processes using the resolved workspaces and production result codec and file materializer. The fixture had no Manager certificate, so desired-state delivery to Manager failed locally before connecting. The store tests ran separately. This exercise did not invoke a model, launch a managed container, verify the administrative binding flow or exercise concurrent edits to the same user's file. See [deployment verification](deployment.md).
