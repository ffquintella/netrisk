using System.Collections.Generic;
using System.Linq;
using DAL.Context;
using DAL.Entities;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using ServerServices.Services;

namespace ServerServices.Tests.Mock;

public class MockDalService
{
    public static IDalService Create()
    {
        var context = MockDbContext.Create();
        var dalService = Substitute.For<IDalService>();
        dalService.GetContext().Returns(context);
        // The scope the production service hands a caller is never null; the mock context is unfiltered, so is this.
        dalService.GetCurrentEntityScope().Returns(EntityScope.Unrestricted);
        return dalService;
    }
}