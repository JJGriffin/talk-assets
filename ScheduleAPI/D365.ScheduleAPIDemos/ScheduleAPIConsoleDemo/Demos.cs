using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.ServiceModel;
using System.Threading;

namespace ScheduleAPIConsoleDemo
{
    public class Demos
    {
        private static readonly TimeSpan CompletionTimeout = TimeSpan.FromMinutes(5);

        private enum OperationSetStatus
        {
            Open = 192350000,
            Pending = 192350001,
            Abandoned = 192350002,
            Completed = 192350003,
            Failed = 192350004
        }

        public static void Execute(IOrganizationService service)
        {
            RequireApis(service, "msdyn_PssCreateV2", "msdyn_PssUpdateV2",
                "msdyn_PssDeleteV2", "msdyn_PssUpdateResourceAssignmentContourV1");
            DemonstrateUnsupportedTransaction(service);
            Pause("Demo 1 complete. Press Return to create a project using the Schedule API.");

            var project = CreateProject(service, "Schedule API V2 demo");
            var projectReference = project.ToEntityReference();
            var teamMember = new Entity("msdyn_projectteam", Guid.NewGuid());
            teamMember["msdyn_name"] = "Schedule API demo team member";
            teamMember["msdyn_project"] = projectReference;
            var teamRequest = new OrganizationRequest("msdyn_CreateTeamMemberV1");
            teamRequest["TeamMember"] = teamMember;
            teamMember.Id = ReadId(service.Execute(teamRequest), "TeamMemberId");
            Console.WriteLine($"Created team member {teamMember.Id}.");

            var bucket = GetBucket(service, projectReference);
            var task1 = GetTask("1WW", projectReference, bucket);
            var task2 = GetTask("2XX", projectReference, bucket, task1.ToEntityReference());
            var task3 = GetTask("3YY", projectReference, bucket);
            var task4 = GetTask("4ZZ", projectReference, bucket);
            var assignment1 = GetResourceAssignment("R1", teamMember, task2, project);
            var assignment2 = GetResourceAssignment("R2", teamMember, task3, project);
            var creates = new[] { task1, task2, task3, task4, assignment1, assignment2 };

            RunOperationSet(service, project.Id, "Demo 2: bulk create", id =>
                CallBulkAction(service, "msdyn_PssCreateV2", id, creates));
            foreach (var entity in creates)
            {
                service.Retrieve(entity.LogicalName, entity.Id, new ColumnSet(false));
            }
            Pause("Demo 2 complete: four tasks and two assignments verified. Press Return to update.");

            var taskUpdate = new Entity(task2.LogicalName, task2.Id);
            taskUpdate["msdyn_subject"] = "Updated Task";
            var projectUpdate = new Entity(project.LogicalName, project.Id);
            projectUpdate["msdyn_subject"] = "Schedule API V2 demo - updated";
            RunOperationSet(service, project.Id, "Demo 3: bulk update", id =>
                CallBulkAction(service, "msdyn_PssUpdateV2", id, taskUpdate, projectUpdate));
            VerifySubject(service, taskUpdate);
            VerifySubject(service, projectUpdate);
            Pause("Demo 3 complete: task and project updates verified. Press Return to update a contour.");

            var contours = new[]
            {
                new UpdatedContour
                {
                    Start = task2.GetAttributeValue<DateTime>("msdyn_scheduledstart"),
                    End = task2.GetAttributeValue<DateTime>("msdyn_scheduledstart").AddDays(1),
                    Minutes = 120
                }
            };
            RunOperationSet(service, project.Id, "Demo 4: assignment contour", id =>
            {
                var request = new OrganizationRequest("msdyn_PssUpdateResourceAssignmentContourV1");
                request["ResourceAssignmentId"] = assignment1.Id.ToString();
                request["UpdatedContours"] = SerializeContours(contours);
                request["OperationSetId"] = id;
                ReadOperationResponse(service.Execute(request));
            });
            var plannedWork = service.Retrieve(assignment1.LogicalName, assignment1.Id,
                new ColumnSet("msdyn_plannedwork")).GetAttributeValue<string>("msdyn_plannedwork");
            VerifyContours(plannedWork, contours);
            Console.WriteLine($"Assignment {assignment1.Id} planned work: {JToken.Parse(plannedWork)}");
            Pause("Demo 4 complete. Press Return to delete one task and one assignment.");

            RunOperationSet(service, project.Id, "Demo 5: partial cleanup", id =>
                CallBulkAction(service, "msdyn_PssDeleteV2", id,
                    new Entity(task4.LogicalName, task4.Id), new Entity(assignment2.LogicalName, assignment2.Id)));
            VerifyDeleted(service, task4);
            VerifyDeleted(service, assignment2);
            Console.WriteLine($"Demo 5 complete. Project {project.Id}, its bucket, team member, three tasks " +
                "and one assignment are intentionally retained for inspection. This is not full cleanup.");
        }

        public static void ExecuteExperimentalV3(IOrganizationService service)
        {
            RequireApis(service, "msdyn_ExecuteOperationSetV3", "msdyn_PssCreateV2", "msdyn_PssDeleteV2");
            Console.WriteLine("Experimental V3: its public metadata does not establish support or completion semantics.");
            var project = CreateProject(service, "Schedule API V3 disposable demo");
            var reference = project.ToEntityReference();
            var bucket = GetBucket(service, reference);
            var existing = GetTask("V3 existing task", reference, bucket);
            var toDelete = GetTask("V3 task to delete", reference, bucket);
            RunOperationSet(service, project.Id, "V3 preparation", id =>
                CallBulkAction(service, "msdyn_PssCreateV2", id, existing, toDelete));

            var created = GetTask("V3 new task", reference, bucket);
            var updated = new Entity(existing.LogicalName, existing.Id);
            updated["msdyn_subject"] = "V3 updated task";
            var request = new OrganizationRequest("msdyn_ExecuteOperationSetV3");
            request["ProjectId"] = project.Id.ToString();
            request["OperationSetDescription"] = "Experimental V3 create/update/delete";
            request["CreateEntityCollection"] = new EntityCollection(new[] { created });
            request["UpdateEntityCollection"] = new EntityCollection(new[] { updated });
            request["DeleteEntityCollection"] = new EntityCollection(new[] { new Entity(toDelete.LogicalName, toDelete.Id) });
            Console.WriteLine($"Submitting V3 for disposable project {project.Id}. Do not retry an ambiguous failure.");
            var response = ReadOperationResponse(service.Execute(request));
            Console.WriteLine($"V3 response: {response.ToString(Formatting.None)}");
            var operationSetId = ReadOperationSetId(response);
            WaitForOperationSet(service, operationSetId, CompletionTimeout);
            service.Retrieve(created.LogicalName, created.Id, new ColumnSet(false));
            VerifySubject(service, updated);
            VerifyDeleted(service, toDelete);
            Console.WriteLine("V3 create/update/delete effects verified.");

            RunOperationSet(service, project.Id, "V3 task cleanup", id =>
                CallBulkAction(service, "msdyn_PssDeleteV2", id,
                    new Entity(created.LogicalName, created.Id), new Entity(existing.LogicalName, existing.Id)));
            VerifyDeleted(service, created);
            VerifyDeleted(service, existing);
            Console.WriteLine($"V3 demo complete. Project {project.Id} and its bucket remain for inspection; " +
                "project deletion is not supported by the Schedule API.");
        }

        public static void ExecutePssErrorDemo(IOrganizationService service)
        {
            Pause("Final demo: deliberately create a circular task dependency to inspect the PSS Error Log. Press Return to continue.");
            RequireApis(service, "msdyn_PssCreateV2");
            var permissionCheck = new QueryExpression("msdyn_psserrorlog")
            {
                ColumnSet = new ColumnSet(false), TopCount = 1
            };
            permissionCheck.Criteria.AddCondition("msdyn_project", ConditionOperator.Equal, Guid.Empty);
            service.RetrieveMultiple(permissionCheck);

            var project = CreateProject(service, "Schedule API deliberate PSS failure demo");
            var reference = project.ToEntityReference();
            var bucket = GetBucket(service, reference);
            var taskA = GetTask("Error demo task A", reference, bucket);
            var taskB = GetTask("Error demo task B", reference, bucket);
            RunOperationSet(service, project.Id, "Error demo: prepare two tasks", id =>
                CallBulkAction(service, "msdyn_PssCreateV2", id, taskA, taskB));

            var dependencyAB = GetDependency(reference, taskA, taskB);
            var dependencyBA = GetDependency(reference, taskB, taskA);
            try
            {
                RunOperationSet(service, project.Id, "DELIBERATE ERROR: circular dependency A -> B -> A", id =>
                    CallBulkAction(service, "msdyn_PssCreateV2", id, dependencyAB, dependencyBA));
            }
            catch (OperationSetFailedException expected)
            {
                Console.WriteLine($"Expected scheduling-engine failure for OperationSet {expected.OperationSetId}.");
                var log = WaitForPssErrorLog(service, expected.OperationSetId, TimeSpan.FromMinutes(1));
                var message = log.GetAttributeValue<string>("msdyn_log");
                if (string.IsNullOrWhiteSpace(message))
                {
                    throw new InvalidOperationException($"PSS Error Log {log.Id} did not return its diagnostic log.");
                }
                Console.WriteLine($"PSS Error Log ID: {log.Id}");
                Console.WriteLine($"Correlation ID: {log.GetAttributeValue<string>("msdyn_correlationid")}");
                Console.WriteLine($"Error code: {log.GetAttributeValue<string>("msdyn_errorcode")}");
                Console.WriteLine($"PSS log: {message}");
                Console.WriteLine("Open Settings > Schedule Integration > PSS Error Logs and locate the printed log ID.");
                Console.WriteLine($"Deliberate error demo complete. Project {project.Id}, its tasks and failure logs remain for inspection.");
                return;
            }
            throw new InvalidOperationException($"The circular dependency unexpectedly completed for project {project.Id}; no PSS failure was demonstrated.");
        }

        private static Entity GetDependency(EntityReference project, Entity predecessor, Entity successor)
        {
            var dependency = new Entity("msdyn_projecttaskdependency", Guid.NewGuid());
            dependency["msdyn_project"] = project;
            dependency["msdyn_predecessortask"] = predecessor.ToEntityReference();
            dependency["msdyn_successortask"] = successor.ToEntityReference();
            dependency["msdyn_linktype"] = new OptionSetValue(192350000);
            return dependency;
        }

        internal static Entity WaitForPssErrorLog(IOrganizationService service, string operationSetId, TimeSpan timeout)
        {
            var watch = Stopwatch.StartNew();
            while (true)
            {
                var set = service.Retrieve("msdyn_operationset", Guid.Parse(operationSetId), new ColumnSet("msdyn_psserrorlog"));
                var logReference = set.GetAttributeValue<EntityReference>("msdyn_psserrorlog");
                if (logReference != null)
                {
                    return service.Retrieve(logReference.LogicalName, logReference.Id,
                        new ColumnSet("msdyn_log", "msdyn_errorcode", "msdyn_correlationid"));
                }
                if (watch.Elapsed >= timeout)
                {
                    throw new TimeoutException($"Failed OperationSet {operationSetId} has no linked PSS Error Log after {timeout}. " +
                        "Check PSS Error Log read privileges and Schedule Integration; no log entry was verified.");
                }
                Thread.Sleep(TimeSpan.FromSeconds(1));
            }
        }

        private static void DemonstrateUnsupportedTransaction(IOrganizationService service)
        {
            var project = new Entity("msdyn_project", Guid.NewGuid());
            project["msdyn_subject"] = "Schedule API unsupported CRUD demo";
            var task = new Entity("msdyn_projecttask", Guid.NewGuid());
            task["msdyn_project"] = project.ToEntityReference();
            task["msdyn_subject"] = "Unsupported task create";
            var request = new ExecuteTransactionRequest
            {
                Requests = new OrganizationRequestCollection
                {
                    new CreateRequest { Target = project },
                    new CreateRequest { Target = task }
                },
                ReturnResponses = true
            };
            try
            {
                service.Execute(request);
                throw new InvalidOperationException(
                    $"Standard task CRUD unexpectedly succeeded. Inspect project {project.Id} and task {task.Id}.");
            }
            catch (FaultException<OrganizationServiceFault> ex)
            {
                Console.WriteLine($"Transaction rejected ({ex.Detail.ErrorCode}): {ex.Detail.Message}");
                Console.WriteLine("All creates in ExecuteTransaction roll back on failure, including the project.");
            }
        }

        private static Entity CreateProject(IOrganizationService service, string subject)
        {
            var project = new Entity("msdyn_project", Guid.NewGuid());
            project["msdyn_subject"] = $"{subject} {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}";
            var request = new OrganizationRequest("msdyn_CreateProjectV1");
            request["Project"] = project;
            project.Id = ReadId(service.Execute(request), "ProjectId");
            Console.WriteLine($"Created project {project.Id}. Project/team creation is outside OperationSets.");
            return project;
        }

        private static Guid ReadId(OrganizationResponse response, string key)
        {
            if (!response.Results.TryGetValue(key, out var value) || !(value is string text) ||
                !Guid.TryParse(text, out var id) || id == Guid.Empty)
            {
                throw new InvalidOperationException($"The API did not return a valid {key} string.");
            }
            return id;
        }

        private static void RequireApis(IOrganizationService service, params string[] names)
        {
            var query = new QueryExpression("customapi") { ColumnSet = new ColumnSet("uniquename") };
            query.Criteria.AddCondition("uniquename", ConditionOperator.In, names.Cast<object>().ToArray());
            query.Criteria.AddCondition("isprivate", ConditionOperator.Equal, false);
            var available = service.RetrieveMultiple(query).Entities
                .Select(entity => entity.GetAttributeValue<string>("uniquename")).ToArray();
            var missing = names.Except(available).ToArray();
            if (missing.Length != 0)
            {
                throw new InvalidOperationException($"Required public APIs are unavailable: {string.Join(", ", missing)}.");
            }
        }

        internal static void RunOperationSet(IOrganizationService service, Guid projectId,
            string description, Action<string> queue)
        {
            var create = new OrganizationRequest("msdyn_CreateOperationSetV1");
            create["ProjectId"] = projectId.ToString();
            create["Description"] = description;
            var id = ReadId(service.Execute(create), "OperationSetId").ToString();
            Console.WriteLine($"Created OperationSet {id}: {description}.");
            var submissionAttempted = false;
            try
            {
                queue(id);
                var execute = new OrganizationRequest("msdyn_ExecuteOperationSetV1");
                execute["OperationSetId"] = id;
                // A transport failure can occur after acceptance; never automatically resubmit or abandon it.
                submissionAttempted = true;
                OrganizationResponse execution;
                try
                {
                    execution = service.Execute(execute);
                }
                catch (FaultException<OrganizationServiceFault> fault)
                {
                    OptionSetValue status;
                    try
                    {
                        status = service.Retrieve("msdyn_operationset", Guid.Parse(id), new ColumnSet("msdyn_status"))
                            .GetAttributeValue<OptionSetValue>("msdyn_status");
                    }
                    catch (Exception lookup)
                    {
                        throw new AggregateException($"Execution fault for OperationSet {id}; its status could not be verified.", fault, lookup);
                    }
                    if (status?.Value == (int)OperationSetStatus.Failed)
                    {
                        throw new OperationSetFailedException(id, fault);
                    }
                    throw;
                }
                var response = ReadOperationResponse(execution);
                if (ReadOperationSetId(response) != id)
                {
                    throw new InvalidOperationException("Execution returned a different OperationSetId.");
                }
                Console.WriteLine($"OperationSet {id} submission acknowledged; waiting for completion.");
                WaitForOperationSet(service, id, CompletionTimeout);
            }
            catch (Exception original)
            {
                Console.Error.WriteLine($"OperationSet {id} did not finish successfully. Inspect Operations Sets and PSS Error Logs.");
                if (!submissionAttempted)
                {
                    try
                    {
                        var abandon = new OrganizationRequest("msdyn_AbandonOperationSetV1");
                        abandon["OperationSetId"] = id;
                        ReadOperationResponse(service.Execute(abandon));
                        Console.Error.WriteLine($"Abandoned unsubmitted OperationSet {id}.");
                    }
                    catch (Exception cleanup)
                    {
                        throw new AggregateException($"OperationSet {id} failed and abandonment also failed.", original, cleanup);
                    }
                }
                throw;
            }
        }

        internal static JToken ReadOperationResponse(OrganizationResponse response)
        {
            if (!response.Results.TryGetValue("OperationSetResponse", out var value) ||
                !(value is string json) || string.IsNullOrWhiteSpace(json))
            {
                throw new InvalidOperationException("The API did not return an OperationSetResponse string.");
            }
            var token = JToken.Parse(json);
            if (!(token is JObject) && !(token is JArray))
            {
                throw new InvalidOperationException("OperationSetResponse must contain a JSON object or array.");
            }
            return token;
        }

        internal static string ReadOperationSetId(JToken response)
        {
            var objects = new[] { response }.Concat(((JContainer)response).Descendants()).OfType<JObject>().ToArray();
            // Live responses also serialize operation details as Key/Value entries, not named JSON properties.
            var values = objects.SelectMany(obj => obj.Properties())
                .Where(property => string.Equals(property.Name, "operationSetId", StringComparison.OrdinalIgnoreCase))
                .Select(property => property.Value)
                .Concat(objects.Where(obj => obj["Key"]?.Type == JTokenType.String &&
                    string.Equals((string)obj["Key"], "operationSetId", StringComparison.OrdinalIgnoreCase))
                    .Select(obj => obj["Value"])).ToArray();
            var ids = new HashSet<Guid>();
            foreach (var value in values)
            {
                if (value == null || value.Type != JTokenType.String || !Guid.TryParse((string)value, out var id) || id == Guid.Empty)
                {
                    throw new InvalidOperationException("OperationSetResponse contains an invalid operationSetId.");
                }
                ids.Add(id);
            }
            if (ids.Count != 1)
            {
                throw new InvalidOperationException("OperationSetResponse must identify exactly one OperationSet.");
            }
            return ids.Single().ToString();
        }

        internal static void CallBulkAction(IOrganizationService service, string action,
            string operationSetId, params Entity[] entities)
        {
            if (entities.Length == 0 || entities.Length > 200)
            {
                throw new ArgumentException("A demo OperationSet must contain between 1 and 200 entity operations.", nameof(entities));
            }
            var request = new OrganizationRequest(action);
            request["EntityCollection"] = new EntityCollection(entities);
            request["OperationSetId"] = operationSetId;
            ReadOperationResponse(service.Execute(request));
        }

        internal static void WaitForOperationSet(IOrganizationService service, string id, TimeSpan timeout)
        {
            var watch = Stopwatch.StartNew();
            while (true)
            {
                var row = service.Retrieve("msdyn_operationset", Guid.Parse(id), new ColumnSet("msdyn_status"));
                var status = row.GetAttributeValue<OptionSetValue>("msdyn_status");
                if (status == null)
                {
                    throw new InvalidOperationException($"OperationSet {id} did not return msdyn_status.");
                }
                switch ((OperationSetStatus)status.Value)
                {
                    case OperationSetStatus.Completed:
                        Console.WriteLine($"OperationSet {id} completed.");
                        return;
                    case OperationSetStatus.Abandoned:
                        throw new InvalidOperationException($"OperationSet {id} is abandoned (status {status.Value}).");
                    case OperationSetStatus.Failed:
                        throw new OperationSetFailedException(id);
                    case OperationSetStatus.Open:
                    case OperationSetStatus.Pending:
                        break;
                    default:
                        throw new InvalidOperationException($"OperationSet {id} has an unknown status {status.Value}.");
                }
                if (watch.Elapsed >= timeout)
                {
                    throw new TimeoutException($"OperationSet {id} did not complete within {timeout}. Do not automatically retry.");
                }
                Thread.Sleep(TimeSpan.FromSeconds(1));
            }
        }

        internal static string SerializeContours(IReadOnlyCollection<UpdatedContour> contours)
        {
            if (contours.Count == 0 || contours.Count > 100)
            {
                throw new ArgumentException("Provide between 1 and 100 contour time slices.", nameof(contours));
            }
            var ordered = contours.OrderBy(item => item.Start).ToArray();
            DateTime? previousEnd = null;
            foreach (var contour in ordered)
            {
                if (contour.Start.Kind != DateTimeKind.Utc || contour.End.Kind != DateTimeKind.Utc ||
                    contour.End <= contour.Start || contour.Minutes < 0 ||
                    contour.Minutes > (decimal)(contour.End - contour.Start).TotalMinutes ||
                    (previousEnd.HasValue && contour.Start < previousEnd.Value))
                {
                    throw new ArgumentException("Contours require nonoverlapping UTC ranges and valid nonnegative minutes.", nameof(contours));
                }
                previousEnd = contour.End;
            }
            return JsonConvert.SerializeObject(ordered);
        }

        internal static void VerifyContours(string plannedWork, IReadOnlyCollection<UpdatedContour> expected)
        {
            if (string.IsNullOrWhiteSpace(plannedWork))
            {
                throw new InvalidOperationException("The assignment did not return planned work.");
            }
            var slices = JArray.Parse(plannedWork).Select(token =>
            {
                if (!(token is JObject row) || row["Start"] == null || row["End"] == null ||
                    (row["Hours"]?.Type != JTokenType.Float && row["Hours"]?.Type != JTokenType.Integer))
                {
                    throw new InvalidOperationException("Planned work must contain Start, End and numeric Hours.");
                }
                var start = row["Start"].ToObject<DateTimeOffset>();
                var end = row["End"].ToObject<DateTimeOffset>();
                var minutes = row["Hours"].Value<decimal>() * 60m;
                if (end <= start || minutes < 0)
                {
                    throw new InvalidOperationException("Planned work contains an invalid time slice.");
                }
                return new { Start = start, End = end, Minutes = minutes };
            }).ToArray();
            foreach (var contour in expected)
            {
                var start = new DateTimeOffset(contour.Start);
                var end = new DateTimeOffset(contour.End);
                var overlapping = slices.Where(slice => slice.Start < end && slice.End > start).ToArray();
                if (overlapping.Any(slice => slice.Start < start || slice.End > end) ||
                    overlapping.Sum(slice => slice.Minutes) != contour.Minutes)
                {
                    throw new InvalidOperationException($"Planned work does not match {contour.Minutes} minutes in {start:o} to {end:o}.");
                }
            }
        }

        private static EntityReference GetBucket(IOrganizationService service, EntityReference project)
        {
            var query = new QueryExpression("msdyn_projectbucket") { ColumnSet = new ColumnSet(false) };
            query.Criteria.AddCondition("msdyn_project", ConditionOperator.Equal, project.Id);
            var buckets = service.RetrieveMultiple(query).Entities;
            if (buckets.Count != 1)
            {
                throw new InvalidOperationException($"Expected one default bucket for new project {project.Id}; found {buckets.Count}.");
            }
            return buckets[0].ToEntityReference();
        }

        private static Entity GetTask(string name, EntityReference project, EntityReference bucket,
            EntityReference parent = null)
        {
            var start = DateTime.UtcNow.Date.AddDays(1);
            while (start.DayOfWeek == DayOfWeek.Saturday || start.DayOfWeek == DayOfWeek.Sunday)
            {
                start = start.AddDays(1);
            }
            var task = new Entity("msdyn_projecttask", Guid.NewGuid());
            task["msdyn_project"] = project;
            task["msdyn_projectbucket"] = bucket;
            task["msdyn_subject"] = name;
            task["msdyn_effort"] = 4d;
            task["msdyn_scheduledstart"] = start;
            task["msdyn_scheduledend"] = start.AddDays(5);
            task["msdyn_LinkStatus"] = new OptionSetValue(192350000);
            if (parent == null)
            {
                task["msdyn_outlinelevel"] = 1;
            }
            else
            {
                task["msdyn_parenttask"] = parent;
            }
            return task;
        }

        private static Entity GetResourceAssignment(string name, Entity teamMember, Entity task, Entity project)
        {
            var assignment = new Entity("msdyn_resourceassignment", Guid.NewGuid());
            assignment["msdyn_projectteamid"] = teamMember.ToEntityReference();
            assignment["msdyn_taskid"] = task.ToEntityReference();
            assignment["msdyn_projectid"] = project.ToEntityReference();
            assignment["msdyn_name"] = name;
            return assignment;
        }

        private static void VerifySubject(IOrganizationService service, Entity expected)
        {
            var actual = service.Retrieve(expected.LogicalName, expected.Id, new ColumnSet("msdyn_subject"));
            if (actual.GetAttributeValue<string>("msdyn_subject") != expected.GetAttributeValue<string>("msdyn_subject"))
            {
                throw new InvalidOperationException($"Subject update was not persisted for {expected.LogicalName} {expected.Id}.");
            }
        }

        private static void VerifyDeleted(IOrganizationService service, Entity entity)
        {
            var query = new QueryExpression(entity.LogicalName) { ColumnSet = new ColumnSet(false), TopCount = 1 };
            query.Criteria.AddCondition(entity.LogicalName + "id", ConditionOperator.Equal, entity.Id);
            if (service.RetrieveMultiple(query).Entities.Count != 0)
            {
                throw new InvalidOperationException($"Deletion was not persisted for {entity.LogicalName} {entity.Id}.");
            }
        }

        private static void Pause(string message)
        {
            Console.WriteLine(message);
            if (!Console.IsInputRedirected)
            {
                Console.ReadLine();
            }
        }
    }

    internal sealed class OperationSetFailedException : InvalidOperationException
    {
        public string OperationSetId { get; }

        public OperationSetFailedException(string operationSetId, Exception innerException = null)
            : base($"OperationSet {operationSetId} failed in the scheduling engine." +
                (innerException == null ? string.Empty : $" {innerException.Message}"), innerException)
        {
            OperationSetId = operationSetId;
        }
    }

    public class UpdatedContour
    {
        [JsonProperty("start")]
        public DateTime Start { get; set; }
        [JsonProperty("end")]
        public DateTime End { get; set; }
        [JsonProperty("minutes")]
        public decimal Minutes { get; set; }
    }
}
