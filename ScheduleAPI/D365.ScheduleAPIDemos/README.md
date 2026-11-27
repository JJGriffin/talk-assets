# Schedule API Demos 

This folder contains a C# Console Application and Microsoft Dataverse Solution with a Power Automate Flow, both of which are designed to demonstrate the functionality on offer as part of the [Dynamics 365 Project Operations Schedule API](https://docs.microsoft.com/en-us/dynamics365/project-operations/project-management/schedule-api-preview?WT.mc_id=BA-MVP-5003861).

## How to Use

### C# Console App

1. Clone the repository
2. Open the **D365.ScheduleAPIDemos** Solution using Visual Studio.
3. Within the **ScheduleAPIConsoleDemo** project, add a new XML file to the project named **local.config**. Populate the file with an adapted version of the following XML, with your environment URL entered. For example, if your environmeht has the URL **https://mycrm.crm11.dynamics.com**:

```xml
<?xml version="1.0" encoding="utf-8" ?>
<appSettings>
	<add key="d365URL" value="https://mycrm.crm11.dynamics.com/" />
</appSettings>
```

4. Restore NuGet packages, build and run the application from Visual Studio, including **Start Debugging / F5**. Confirm the displayed environment is **non-production**, then type `RUN` for the default demos or `RUN V3` to also include the optional V3 demos. No debug command-line arguments are required to toggle V3. The default run includes a final, deliberate scheduling failure. Sign in as an interactive user with a Microsoft Project license; application users are not supported by the Schedule APIs.
5. Press Return between demos. Redirected input skips these pauses but still requires the initial `RUN` confirmation.

#### Console demos

The default run demonstrates:

1. An unsupported project/task CRUD transaction. A failed `ExecuteTransactionRequest` rolls back both creates.
2. Project and team-member creation using the returned IDs, followed by a single `msdyn_PssCreateV2` request containing four tasks and two assignments.
3. `msdyn_PssUpdateV2` with ID-bearing entities containing only changed attributes.
4. `msdyn_PssUpdateResourceAssignmentContourV1` with a serialized JSON array of UTC `start`, `end`, and `minutes` values. The example allocates 120 minutes on the first task day and verifies the returned planned-work `Start`, `End` and `Hours` slices total exactly 120 minutes in that interval. Ensure the target project/resource calendars permit that allocation; API validation remains authoritative.
5. `msdyn_PssDeleteV2` to delete one task and one assignment. The project, default bucket, team member, three tasks and one assignment remain for inspection. This is **partial cleanup**, not a project-deletion demo.
6. A deliberate PSS failure on a separate disposable project, described below. If you selected `RUN V3`, the optional V3 demo runs between steps 5 and 6.

#### Deliberate PSS Error Log demo

The final demo creates a separate project and two tasks, then submits reciprocal finish-to-start dependencies (`A -> B` and `B -> A`) in one OperationSet. This is a scheduling-engine error, not a manually fabricated log entry or the immediate CRUD rejection from Demo 1.

The demo only treats the failure as expected after Dataverse confirms **Failed** status and the linked **PSS Error Log** can be retrieved. It handles either a fault returned by execution or a failure detected during polling. It prints the project ID, OperationSet ID, PSS Error Log ID, correlation ID, error code and diagnostic log. Open **Settings > Schedule Integration > PSS Error Logs** and locate that log ID.

The disposable project, tasks and failure logs remain for inspection. Do not retry the failed set automatically. Unrelated exceptions, unexpected success, and missing logs still stop the app with an error; only the verified deliberate failure completes normally.

The user needs at least user-level **read access to PSS Error Log**. Microsoft documents that the system does not create the log record without that access. The sample checks read access before creating this demo's project and waits up to one minute for the failed set's log link. See [Project scheduling logs](https://learn.microsoft.com/en-us/dynamics365/project-operations/project-management/schedule-api-logs).

Live validation on 27 November 2026 confirmed a Failed OperationSet and a linked `PssClientErrorException` log containing `E_BATCHFAILED` / `E_DUPPRED` ("Duplicate predecessor"). Error details may vary by environment/version; the demo verifies the actual failed state and log rather than assuming a particular message.

Bulk actions use `EntityCollection`, not the V1 `Entity` parameter. Creation IDs are preallocated for task/assignment references. The default bucket is fetched once by project ID, without assuming its localized name.

The documented sequence remains `msdyn_CreateOperationSetV1`, bulk V2 action, then `msdyn_ExecuteOperationSetV1`. Each set contains at most 200 entity operations; one bulk call does not count as one operation for that limit. Each user can have at most 10 open sets. Contour updates accept at most 100 nonoverlapping time slices, and each contour action counts as one operation.

Execution acknowledges submission, not completion. The sample polls `msdyn_operationset.msdyn_status` for up to five minutes and verifies the resulting records before proceeding. The inspected environment exposes Open, Pending, Abandoned, Completed and Failed states. Failure, unknown/missing status and timeout stop the demo. Inspect **Settings > Schedule Integration > Operations Sets** and **PSS Error Logs** using the printed IDs before retrying. Unsubmitted sets are abandoned on errors; ambiguous submission failures are never automatically retried or abandoned.

`OperationSetResponse` is a JSON-encoded string. The sample preserves object/array responses instead of assuming a single V1 DTO, and looks for `operationSetId` (not the obsolete `createOperationSetId`) when checking completion. Live V2 and ExecuteOperationSetV1 responses were observed to contain a `<OperationSetResponses>k__BackingField` array of `{"Key":"operationSetId","Value":"..."}` entries. The parser supports these entries as well as named JSON properties, without depending on the compiler-generated wrapper name.

#### Opt-in experimental V3

At the initial confirmation, enter `RUN V3` to include the V3 demo after the normal V2/contour demos and before the final deliberate-error demo. Alternatively, `ScheduleAPIConsoleDemo.exe --experimental-v3` preserves the **V3-only** command-line mode (without the other demos or final error). It prepares two tasks with V2, then submits one `msdyn_ExecuteOperationSetV3` request that creates a task, updates another, and deletes the third. After completion/read-back, it removes the remaining demo tasks using V2. The project and bucket remain.

The live environment inspected on 27 November 2026 exposes these public global actions:

| Action | Inputs |
| --- | --- |
| `msdyn_PssCreateV2`, `msdyn_PssUpdateV2`, `msdyn_PssDeleteV2` | `EntityCollection`, `OperationSetId` |
| `msdyn_ExecuteOperationSetV2` | `OperationSetId` |
| `msdyn_ExecuteOperationSetV3` | `ProjectId`, `OperationSetDescription`, optional `CreateEntityCollection`, `UpdateEntityCollection`, `DeleteEntityCollection` |
| `msdyn_PssUpdateResourceAssignmentContourV1` | `ResourceAssignmentId`, `UpdatedContours`, `OperationSetId` |

All ID and contour JSON parameters are strings; collections are SDK `EntityCollection` values. All these actions return `OperationSetResponse` as a string. Global Web API action routes follow `POST [environment]/api/data/v9.2/[action name]`.

The [Schedule API overview](https://learn.microsoft.com/en-us/dynamics365/project-operations/project-management/schedule-api-preview) and [V2 walkthrough](https://learn.microsoft.com/en-us/dynamics365/project-operations/project-management/scheduling-apis-powerautomate-v2) document the main sequence. They do not currently list ExecuteOperationSetV2/V3 in their API inventory. API presence alone does not establish support, licensing, transaction/completion semantics or the inner JSON schema. The V3 demo therefore requires explicit opt-in, checks availability before creating records, prints its actual response, and fails explicitly if it cannot identify a single OperationSet. Do not use it in production without further validation.

#### Validation

From this solution directory:

```powershell
MSBuild .\D365.ScheduleAPIDemos.sln /t:Restore,Rebuild /p:RestorePackagesConfig=true /p:Configuration=Release
dotnet test .\ScheduleAPIConsoleDemo.Tests\ScheduleAPIConsoleDemo.Tests.csproj --no-build --no-restore --configuration Release
```

The regression tests use a fake organization service and do not connect to Dataverse. Live runs are separate, require the `RUN` confirmation, and leave the records described above.

Live validation on 27 November 2026 confirmed bulk V2 create/update/delete, the contour update (two hours on the requested day), and V3 create/update/delete effects in the trial environment. The V3 response used Key/Value entries including `OperationSetId`, `correlationId`, and JSON-encoded `CreateResponse`, `UpdateResponse` and `DeleteResponse` detail strings. These observations are environment-specific, not a general support guarantee.

### Solution

1. Import the **ScheduleAPIDemos_1_0_0_1.zip** into your Dataverse environment which contains Dynamics 365 Project Operations.
2. Ensure that you have at least 1 Contact row present in the system.
3. Navigate to the Solution and to the **Schedule API Demo** cloud flow.
4. Select **Run**. You will be prompted to provide a name for the Project that will be created.
5. Observe the Flow executing. It will take approximately 2 minutes and the end result will be a Project containing a list of sample Team Members and Project Tasks.