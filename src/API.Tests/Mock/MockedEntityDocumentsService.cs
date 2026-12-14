using System;
using System.Collections.Generic;
using DAL.Entities;
using Model.Entities;
using Model.Exceptions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using ServerServices.Interfaces;

namespace API.Tests.Mock;

/// <summary>
/// A deterministic <see cref="IEntityDocumentsService"/> for <c>EntityDocumentsControllerTest</c> (T504). The entity
/// id drives each branch of the controller's error mapping: <see cref="Invalid"/>, <see cref="Missing"/>,
/// <see cref="Full"/> and <see cref="Broken"/>; any other entity succeeds.
/// </summary>
public static class MockedEntityDocumentsService
{
    public const int Process = 10;
    public const int Invalid = 400;
    public const int Missing = 404;
    public const int Full = 409;
    public const int Broken = 500;

    private static Exception FailureFor(int entityId) => entityId switch
    {
        Invalid => new InvalidParameterException("entityId", "Only a business process carries documents."),
        Missing => new DataNotFoundException("entities", entityId.ToString()),
        Full => new RuleBrokenException("A business process may carry at most 50 documents.", "document_limit_reached"),
        _ => new InvalidOperationException("boom")
    };

    private static readonly int[] Failing = [Invalid, Missing, Full, Broken];

    public static EntityDocument DocumentFor(int entityId, string uniqueName = "u-1") => new()
    {
        Name = "procedure.pdf", UniqueName = uniqueName, Type = "application/pdf", OwnerId = 1, Size = 3,
        EntityId = entityId, Timestamp = new DateTime(2026, 12, 14)
    };

    public static IEntityDocumentsService Create()
    {
        var service = Substitute.For<IEntityDocumentsService>();

        service.GetDocumentsAsync(Arg.Any<int>())
            .Returns(call => new List<EntityDocument>
                { DocumentFor(call.ArgAt<int>(0), "u-1"), DocumentFor(call.ArgAt<int>(0), "u-2") });

        service.AttachDocumentAsync(Arg.Any<int>(), Arg.Any<EntityDocumentUploadRequest>(), Arg.Any<User>())
            .Returns(call => DocumentFor(call.ArgAt<int>(0)));

        foreach (var entityId in Failing)
        {
            var failure = FailureFor(entityId);
            service.GetDocumentsAsync(entityId).ThrowsAsync(failure);
            service.AttachDocumentAsync(entityId, Arg.Any<EntityDocumentUploadRequest>(), Arg.Any<User>())
                .ThrowsAsync(failure);
            service.DeleteDocumentAsync(entityId, Arg.Any<string>(), Arg.Any<User>()).ThrowsAsync(failure);
        }

        return service;
    }
}
