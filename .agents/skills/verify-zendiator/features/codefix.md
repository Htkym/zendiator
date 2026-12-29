# Packaged Roslyn code actions

Run `& $skill -Mode Drive @inputs @run -Cases codefix`. The selected SDK must contain dotnet-format and its Roslyn Workspaces assemblies.

The [host](../fixtures/FixHost/FixProbe.cs) uses the analyzers resolved in the consumer project. Keep the original source, rejected build, control source, edited source, generated C#, action report and DLL hashes. The missing handler attribute must cause ZEN0035. Apply the offered change, then rebuild and execute the consumer. Require 42, Hello, Ada! and the transformed items 20 and 40. An invalid cache value must produce no missing-handler action.

Read codefix-provenance.json to confirm the loaded generator, migration analyzer, provider, runtime and contract DLLs match the pinned packages. The code-fix tests exercise handler creation, v1 middleware migration and solution-wide Fix All independently. Require the ZEN2003 analyzer at Info severity. Check all six diagnostic IDs, including ZEN2010 and ZEN2030. ZEN0035 and ZEN2001 must support document, project and solution scope. [Migration tests](../../../../tests/Zendiator.CodeFixes.Tests/MediatRMigrationTests.cs) apply the action across documents, remove MediatR references and run the result.
