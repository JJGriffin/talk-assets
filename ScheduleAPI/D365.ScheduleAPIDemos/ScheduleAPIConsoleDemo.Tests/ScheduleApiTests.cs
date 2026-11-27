using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.ServiceModel;

namespace ScheduleAPIConsoleDemo.Tests
{
    [TestClass]
    public class ScheduleApiTests
    {
        [TestMethod]
        [DataRow("RUN", true, false)]
        [DataRow("RUN V3", true, true)]
        [DataRow("CANCEL", false, false)]
        [DataRow(null, false, false)]
        public void StartupSelectionRequiresExplicitV3OptIn(string input, bool accepted, bool includeV3)
        {
            Assert.AreEqual(accepted, Program.TrySelectRun(input, out var actualV3));
            Assert.AreEqual(includeV3, actualV3);
        }

        [TestMethod]
        public void DeliberateFailureUsesCircularDependenciesAndReadsTheLinkedPssLog()
        {
            var service = new FlowService { FailDependencyCycle = true };
            var input = Console.In;
            try
            {
                Console.SetIn(new StringReader("\n"));
                Demos.ExecutePssErrorDemo(service);
            }
            finally
            {
                Console.SetIn(input);
            }
            var dependencies = service.Requests.Where(request => request.RequestName == "msdyn_PssCreateV2")
                .Select(request => (EntityCollection)request["EntityCollection"])
                .Single(collection => collection.Entities[0].LogicalName == "msdyn_projecttaskdependency").Entities;
            Assert.AreEqual(2, dependencies.Count);
            Assert.AreEqual(dependencies[0].GetAttributeValue<EntityReference>("msdyn_predecessortask").Id,
                dependencies[1].GetAttributeValue<EntityReference>("msdyn_successortask").Id);
            Assert.AreEqual(dependencies[0].GetAttributeValue<EntityReference>("msdyn_successortask").Id,
                dependencies[1].GetAttributeValue<EntityReference>("msdyn_predecessortask").Id);
            Assert.AreEqual(1, service.PssLogReads);
            Assert.IsFalse(service.Requests.Any(request => request.RequestName == "msdyn_AbandonOperationSetV1"));
        }

        [TestMethod]
        public void UnexpectedSuccessDoesNotClaimAPssFailure()
        {
            var service = new FlowService();
            var input = Console.In;
            try
            {
                Console.SetIn(new StringReader("\n"));
                Assert.ThrowsExactly<InvalidOperationException>(() => Demos.ExecutePssErrorDemo(service));
            }
            finally
            {
                Console.SetIn(input);
            }
            Assert.AreEqual(0, service.PssLogReads);
        }

        [TestMethod]
        public void MissingPssLogIsAnExplicitTimeoutNotSuccessfulErrorDemo()
        {
            var service = new FakeService();
            Assert.ThrowsExactly<TimeoutException>(() =>
                Demos.WaitForPssErrorLog(service, service.OperationSetId.ToString(), TimeSpan.Zero));
        }

        [TestMethod]
        public void ExecutionFaultIsExpectedOnlyWhenServerConfirmsFailedStatus()
        {
            var fault = new FaultException<OrganizationServiceFault>(new OrganizationServiceFault
            {
                Message = "PSS batch failed."
            });
            var service = new FakeService
            {
                FailAction = "msdyn_ExecuteOperationSetV1", Failure = fault, Status = 192350004
            };
            var failed = Assert.ThrowsExactly<OperationSetFailedException>(() =>
                Demos.RunOperationSet(service, Guid.NewGuid(), "test", id => { }));
            Assert.AreSame(fault, failed.InnerException);
            service.Status = 192350000;
            var unexpected = Assert.ThrowsExactly<FaultException<OrganizationServiceFault>>(() =>
                Demos.RunOperationSet(service, Guid.NewGuid(), "test", id => { }));
            Assert.AreSame(fault, unexpected);
        }

        [TestMethod]
        public void DefaultDemoUsesReturnedIdsOneBucketLookupAndSparseBulkUpdates()
        {
            var service = new FlowService();
            var input = Console.In;
            try
            {
                Console.SetIn(new StringReader(new string('\n', 10)));
                Demos.Execute(service);
            }
            finally
            {
                Console.SetIn(input);
            }
            Assert.AreEqual(1, service.BucketLookups);
            var create = service.Requests.Single(request => request.RequestName == "msdyn_PssCreateV2");
            var entities = ((EntityCollection)create["EntityCollection"]).Entities;
            Assert.AreEqual(6, entities.Count);
            foreach (var task in entities.Where(entity => entity.LogicalName == "msdyn_projecttask"))
            {
                Assert.AreEqual(service.ProjectId, task.GetAttributeValue<EntityReference>("msdyn_project").Id);
            }
            foreach (var assignment in entities.Where(entity => entity.LogicalName == "msdyn_resourceassignment"))
            {
                Assert.AreEqual(service.TeamMemberId, assignment.GetAttributeValue<EntityReference>("msdyn_projectteamid").Id);
            }
            var update = service.Requests.Single(request => request.RequestName == "msdyn_PssUpdateV2");
            Assert.IsTrue(((EntityCollection)update["EntityCollection"]).Entities.All(entity =>
                entity.Attributes.Count == 1 && entity.Attributes.ContainsKey("msdyn_subject")));
        }

        [TestMethod]
        public void ExperimentalDemoUsesV3CollectionsWithoutOperationSetIdAndCleansUpTasks()
        {
            var service = new FlowService();
            Demos.ExecuteExperimentalV3(service);
            var request = service.Requests.Single(item => item.RequestName == "msdyn_ExecuteOperationSetV3");
            Assert.IsFalse(request.Parameters.ContainsKey("OperationSetId"));
            Assert.AreEqual(service.ProjectId.ToString(), request["ProjectId"]);
            foreach (var parameter in new[] { "CreateEntityCollection", "UpdateEntityCollection", "DeleteEntityCollection" })
            {
                Assert.AreEqual(1, ((EntityCollection)request[parameter]).Entities.Count);
            }
            Assert.IsFalse(service.Rows.Values.Any(entity => entity.LogicalName == "msdyn_projecttask"));
        }

        [TestMethod]
        public void BulkDeleteUsesEntityCollectionWithIdOnlyEntities()
        {
            var service = new FakeService();
            var entities = new[] { new Entity("msdyn_projecttask", Guid.NewGuid()), new Entity("msdyn_resourceassignment", Guid.NewGuid()) };
            Demos.CallBulkAction(service, "msdyn_PssDeleteV2", service.OperationSetId.ToString(), entities);
            var request = service.Requests.Single();
            Assert.AreEqual("msdyn_PssDeleteV2", request.RequestName);
            Assert.IsFalse(request.Parameters.ContainsKey("Entity"));
            var actual = (EntityCollection)request["EntityCollection"];
            CollectionAssert.AreEqual(entities.Select(entity => entity.Id).ToArray(), actual.Entities.Select(entity => entity.Id).ToArray());
            Assert.IsTrue(actual.Entities.All(entity => entity.Attributes.Count == 0));
        }

        [TestMethod]
        public void BulkOperationLimitAccepts200AndRejects201BeforeCallingService()
        {
            var service = new FakeService();
            var entities = Enumerable.Range(0, 201).Select(index => new Entity("msdyn_projecttask", Guid.NewGuid())).ToArray();
            Demos.CallBulkAction(service, "msdyn_PssCreateV2", service.OperationSetId.ToString(), entities.Take(200).ToArray());
            Assert.ThrowsExactly<ArgumentException>(() => Demos.CallBulkAction(service, "msdyn_PssCreateV2", service.OperationSetId.ToString(), entities));
            Assert.AreEqual(1, service.Requests.Count);
        }

        [TestMethod]
        public void ResponsesPreserveObjectArrayAndNestedOperationSetIds()
        {
            var id = Guid.NewGuid();
            foreach (var json in new[]
            {
                $"{{\"operationSetId\":\"{id}\"}}",
                $"[{{\"operationSetId\":\"{id}\"}},{{\"operationSetId\":\"{id}\"}}]",
                $"{{\"result\":{{\"OperationSetId\":\"{id}\"}},\"details\":[]}}",
                $"{{\"<OperationSetResponses>k__BackingField\":[{{\"Key\":\"operationSetId\",\"Value\":\"{id}\"}},{{\"Key\":\"correlationId\",\"Value\":\"{Guid.NewGuid()}\"}}]}}"
            })
            {
                var response = new OrganizationResponse();
                response["OperationSetResponse"] = json;
                Assert.AreEqual(id.ToString(), Demos.ReadOperationSetId(Demos.ReadOperationResponse(response)));
            }
        }

        [TestMethod]
        public void InvalidResponseContractsAreExplicitErrors()
        {
            var missing = new OrganizationResponse();
            Assert.ThrowsExactly<InvalidOperationException>(() => Demos.ReadOperationResponse(missing));
            missing["OperationSetResponse"] = "{}";
            Assert.ThrowsExactly<InvalidOperationException>(() => Demos.ReadOperationSetId(Demos.ReadOperationResponse(missing)));
            missing["OperationSetResponse"] = "true";
            Assert.ThrowsExactly<InvalidOperationException>(() => Demos.ReadOperationResponse(missing));
            missing["OperationSetResponse"] = "{";
            Assert.ThrowsExactly<JsonReaderException>(() => Demos.ReadOperationResponse(missing));
            missing["OperationSetResponse"] = $"[{{\"operationSetId\":\"{Guid.NewGuid()}\"}},{{\"operationSetId\":\"{Guid.NewGuid()}\"}}]";
            Assert.ThrowsExactly<InvalidOperationException>(() => Demos.ReadOperationSetId(Demos.ReadOperationResponse(missing)));
            missing["OperationSetResponse"] = "[{\"Key\":\"operationSetId\"}]";
            Assert.ThrowsExactly<InvalidOperationException>(() => Demos.ReadOperationSetId(Demos.ReadOperationResponse(missing)));
        }

        [TestMethod]
        public void QueueFailureAbandonsAndPreservesOriginalException()
        {
            var service = new FakeService();
            var failure = new InvalidOperationException("Queue failed");
            var actual = Assert.ThrowsExactly<InvalidOperationException>(() =>
                Demos.RunOperationSet(service, Guid.NewGuid(), "test", id => { throw failure; }));
            Assert.AreSame(failure, actual);
            CollectionAssert.AreEqual(new[] { "msdyn_CreateOperationSetV1", "msdyn_AbandonOperationSetV1" },
                service.Requests.Select(request => request.RequestName).ToArray());
        }

        [TestMethod]
        public void AbandonFailureReportsBothErrors()
        {
            var original = new InvalidOperationException("Queue failed");
            var cleanup = new InvalidOperationException("Abandon failed");
            var service = new FakeService { FailAction = "msdyn_AbandonOperationSetV1", Failure = cleanup };
            var actual = Assert.ThrowsExactly<AggregateException>(() =>
                Demos.RunOperationSet(service, Guid.NewGuid(), "test", id => { throw original; }));
            CollectionAssert.AreEqual(new Exception[] { original, cleanup }, actual.InnerExceptions.ToArray());
        }

        [TestMethod]
        public void AmbiguousSubmissionFailureIsNotRetriedOrAbandoned()
        {
            var service = new FakeService { FailAction = "msdyn_ExecuteOperationSetV1" };
            Assert.ThrowsExactly<InvalidOperationException>(() =>
                Demos.RunOperationSet(service, Guid.NewGuid(), "test", id => { }));
            CollectionAssert.AreEqual(new[] { "msdyn_CreateOperationSetV1", "msdyn_ExecuteOperationSetV1" },
                service.Requests.Select(request => request.RequestName).ToArray());
        }

        [TestMethod]
        public void CompletionRejectsFailureUnknownAndMissingStatus()
        {
            var service = new FakeService();
            Demos.WaitForOperationSet(service, service.OperationSetId.ToString(), TimeSpan.Zero);
            foreach (var status in new int?[] { 192350002, 999, null })
            {
                service.Status = status;
                Assert.ThrowsExactly<InvalidOperationException>(() =>
                    Demos.WaitForOperationSet(service, service.OperationSetId.ToString(), TimeSpan.Zero));
            }
            service.Status = 192350004;
            var failed = Assert.ThrowsExactly<OperationSetFailedException>(() =>
                Demos.WaitForOperationSet(service, service.OperationSetId.ToString(), TimeSpan.Zero));
            Assert.AreEqual(service.OperationSetId.ToString(), failed.OperationSetId);
            service.Status = 192350001;
            Assert.ThrowsExactly<TimeoutException>(() =>
                Demos.WaitForOperationSet(service, service.OperationSetId.ToString(), TimeSpan.Zero));
        }

        [TestMethod]
        public void ContoursEnforce100SliceLimitAndUtcJsonShape()
        {
            var start = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);
            var slices = Enumerable.Range(0, 101).Select(index => new UpdatedContour
            {
                Start = start.AddDays(index), End = start.AddDays(index + 1), Minutes = 120
            }).ToArray();
            var json = JArray.Parse(Demos.SerializeContours(slices.Take(100).ToArray()));
            Assert.AreEqual(100, json.Count);
            CollectionAssert.AreEquivalent(new[] { "start", "end", "minutes" }, ((JObject)json[0]).Properties().Select(property => property.Name).ToArray());
            Assert.AreEqual(120m, (decimal)json[0]["minutes"]);
            Assert.IsTrue(Demos.SerializeContours(slices.Take(1).ToArray()).Contains("T00:00:00Z"));
            Assert.ThrowsExactly<ArgumentException>(() => Demos.SerializeContours(slices));
        }

        [TestMethod]
        public void ContoursRejectOverlapLocalDatesAndInvalidMinutes()
        {
            var start = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);
            foreach (var slice in new[]
            {
                new UpdatedContour { Start = start, End = start, Minutes = 1 },
                new UpdatedContour { Start = start, End = start.AddHours(1), Minutes = -1 },
                new UpdatedContour { Start = start, End = start.AddHours(1), Minutes = 61 },
                new UpdatedContour { Start = DateTime.SpecifyKind(start, DateTimeKind.Local), End = start.AddHours(1), Minutes = 1 }
            })
            {
                Assert.ThrowsExactly<ArgumentException>(() => Demos.SerializeContours(new[] { slice }));
            }
            var valid = new UpdatedContour { Start = start, End = start.AddHours(1), Minutes = 1 };
            Assert.ThrowsExactly<ArgumentException>(() => Demos.SerializeContours(new[] { valid, valid }));
        }

        [TestMethod]
        public void PlannedWorkVerificationChecksActualMinutesNotJustAnyChange()
        {
            var start = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);
            var expected = new[] { new UpdatedContour { Start = start, End = start.AddDays(1), Minutes = 120 } };
            const string captured = "[{\"End\":\"2026-11-30T17:00:00Z\",\"Hours\":2,\"Start\":\"2026-11-30T09:00:00Z\"}," +
                "{\"End\":\"2026-12-01T17:00:00Z\",\"Hours\":0.8,\"Start\":\"2026-12-01T09:00:00Z\"}]";
            Demos.VerifyContours(captured, expected);
            Assert.ThrowsExactly<InvalidOperationException>(() => Demos.VerifyContours(captured.Replace("\"Hours\":2", "\"Hours\":1"), expected));
            Assert.ThrowsExactly<InvalidOperationException>(() => Demos.VerifyContours("[]", expected));
            Assert.ThrowsExactly<InvalidOperationException>(() => Demos.VerifyContours("[{\"minutes\":120}]", expected));
        }

        private class FakeService : IOrganizationService
        {
            public Guid OperationSetId { get; } = Guid.NewGuid();
            public List<OrganizationRequest> Requests { get; } = new List<OrganizationRequest>();
            public string FailAction { get; set; }
            public Exception Failure { get; set; } = new InvalidOperationException("Service failed");
            public int? Status { get; set; } = 192350003;
            public EntityReference PssLogReference { get; set; }
            public int PssLogReads { get; private set; }

            public virtual OrganizationResponse Execute(OrganizationRequest request)
            {
                Requests.Add(request);
                if (request.RequestName == FailAction)
                {
                    throw Failure;
                }
                var response = new OrganizationResponse();
                response["OperationSetId"] = OperationSetId.ToString();
                response["OperationSetResponse"] = $"{{\"<OperationSetResponses>k__BackingField\":[{{\"Key\":\"operationSetId\",\"Value\":\"{OperationSetId}\"}}]}}";
                return response;
            }

            public virtual Entity Retrieve(string entityName, Guid id, ColumnSet columnSet)
            {
                var result = new Entity(entityName, id);
                if (Status.HasValue)
                {
                    result["msdyn_status"] = new OptionSetValue(Status.Value);
                }
                if (entityName == "msdyn_operationset" && PssLogReference != null)
                {
                    result["msdyn_psserrorlog"] = PssLogReference;
                }
                if (entityName == "msdyn_psserrorlog")
                {
                    PssLogReads++;
                    result["msdyn_log"] = "Circular task dependency rejected by scheduler.";
                    result["msdyn_errorcode"] = "test-cycle";
                    result["msdyn_correlationid"] = Guid.NewGuid().ToString();
                }
                return result;
            }

            public Guid Create(Entity entity) => throw new NotSupportedException();
            public void Update(Entity entity) => throw new NotSupportedException();
            public void Delete(string entityName, Guid id) => throw new NotSupportedException();
            public virtual EntityCollection RetrieveMultiple(QueryBase query) => throw new NotSupportedException();
            public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
            public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) => throw new NotSupportedException();
        }

        private sealed class FlowService : FakeService
        {
            public Guid ProjectId { get; } = Guid.NewGuid();
            public Guid TeamMemberId { get; } = Guid.NewGuid();
            public int BucketLookups { get; private set; }
            public Dictionary<Guid, Entity> Rows { get; } = new Dictionary<Guid, Entity>();
            public bool FailDependencyCycle { get; set; }

            public override OrganizationResponse Execute(OrganizationRequest request)
            {
                switch (request.RequestName)
                {
                    case "ExecuteTransaction":
                        throw new FaultException<OrganizationServiceFault>(new OrganizationServiceFault
                        {
                            ErrorCode = -1, Message = "Scheduling CRUD rejected."
                        });
                    case "msdyn_CreateProjectV1":
                    case "msdyn_CreateTeamMemberV1":
                        Requests.Add(request);
                        var isProject = request.RequestName == "msdyn_CreateProjectV1";
                        var entity = (Entity)request[isProject ? "Project" : "TeamMember"];
                        var created = new Entity(entity.LogicalName, isProject ? ProjectId : TeamMemberId);
                        foreach (var pair in entity.Attributes)
                        {
                            created[pair.Key] = pair.Value;
                        }
                        Rows[created.Id] = created;
                        var response = new OrganizationResponse();
                        response[isProject ? "ProjectId" : "TeamMemberId"] = created.Id.ToString();
                        return response;
                    case "msdyn_PssCreateV2":
                    case "msdyn_PssUpdateV2":
                    case "msdyn_PssDeleteV2":
                        Apply((EntityCollection)request["EntityCollection"], request.RequestName);
                        if (FailDependencyCycle && ((EntityCollection)request["EntityCollection"]).Entities
                            .Any(item => item.LogicalName == "msdyn_projecttaskdependency"))
                        {
                            Status = 192350004;
                            PssLogReference = new EntityReference("msdyn_psserrorlog", Guid.NewGuid());
                        }
                        break;
                    case "msdyn_PssUpdateResourceAssignmentContourV1":
                        var plannedWork = new JArray(JArray.Parse((string)request["UpdatedContours"]).Select(contour => new JObject
                        {
                            ["Start"] = contour["start"],
                            ["End"] = contour["end"],
                            ["Hours"] = contour["minutes"].Value<decimal>() / 60m
                        }));
                        Rows[Guid.Parse((string)request["ResourceAssignmentId"])]["msdyn_plannedwork"] = plannedWork.ToString();
                        break;
                    case "msdyn_ExecuteOperationSetV3":
                        Apply((EntityCollection)request["CreateEntityCollection"], "msdyn_PssCreateV2");
                        Apply((EntityCollection)request["UpdateEntityCollection"], "msdyn_PssUpdateV2");
                        Apply((EntityCollection)request["DeleteEntityCollection"], "msdyn_PssDeleteV2");
                        break;
                    case "msdyn_ExecuteOperationSetV1":
                        if (FailDependencyCycle && Status == 192350004)
                        {
                            Requests.Add(request);
                            throw new FaultException<OrganizationServiceFault>(new OrganizationServiceFault
                            {
                                Message = "PSS duplicate predecessor error."
                            });
                        }
                        break;
                }
                return base.Execute(request);
            }

            private void Apply(EntityCollection entities, string action)
            {
                foreach (var entity in entities.Entities)
                {
                    if (action == "msdyn_PssDeleteV2")
                    {
                        Rows.Remove(entity.Id);
                    }
                    else if (action == "msdyn_PssCreateV2")
                    {
                        Rows.Add(entity.Id, entity);
                    }
                    else
                    {
                        foreach (var pair in entity.Attributes)
                        {
                            Rows[entity.Id][pair.Key] = pair.Value;
                        }
                    }
                }
            }

            public override Entity Retrieve(string entityName, Guid id, ColumnSet columnSet) =>
                entityName == "msdyn_operationset" || entityName == "msdyn_psserrorlog"
                    ? base.Retrieve(entityName, id, columnSet) : Rows[id];

            public override EntityCollection RetrieveMultiple(QueryBase query)
            {
                var expression = (QueryExpression)query;
                if (expression.EntityName == "customapi")
                {
                    return new EntityCollection(expression.Criteria.Conditions[0].Values.Select(name =>
                    {
                        var api = new Entity("customapi", Guid.NewGuid());
                        api["uniquename"] = name;
                        return api;
                    }).ToArray());
                }
                if (expression.EntityName == "msdyn_projectbucket")
                {
                    BucketLookups++;
                    Assert.IsFalse(expression.Criteria.Conditions.Any(condition => condition.AttributeName == "msdyn_name"));
                    return new EntityCollection(new[] { new Entity("msdyn_projectbucket", Guid.NewGuid()) });
                }
                var id = (Guid)expression.Criteria.Conditions.Single().Values.Single();
                return new EntityCollection(Rows.ContainsKey(id) ? new[] { Rows[id] } : Array.Empty<Entity>());
            }
        }
    }
}
