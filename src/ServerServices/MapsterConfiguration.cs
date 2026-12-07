using Mapster;
using DAL.Entities;
using DAL.EntitiesDto;
using Model.DTO;

namespace ServerServices;

public static class MapsterConfiguration
{
    public static void RegisterMappings()
    {
        // Track 6 Phase 4: User.Email is now a string column (was a UTF-8 BLOB), so it auto-maps to UserDto.Email.
        TypeAdapterConfig<User, UserDto>.NewConfig()
            .Map(dest => dest.UserName, src => src.Login)
            .Map(dest => dest.Id, src => src.Value);

        // S60 (T431, threat case 12): the sign-in state and the date that revokes sessions are read-only to a client. They
        // are written only by the security-key operations; a create starts in Password, an edit keeps the row's values.
        TypeAdapterConfig<UserDto, User>.NewConfig()
            .Map(dest => dest.Login, src => src.UserName)
            .Map(dest => dest.Value, src => src.Id)
            .Ignore(dest => dest.SignInMethod)
            .Ignore(dest => dest.SecurityKeyEnrolmentRequired)
            .Ignore(dest => dest.LastPasswordChangeDate);
        
        TypeAdapterConfig<AssessmentAnswer, AssessmentAnswerDto>.NewConfig()
            .Map(dest => dest.Assessment, src => src.Assessment)
            .Map(dest => dest.Question, src => src.Question);

        TypeAdapterConfig<AssessmentAnswerDto, AssessmentAnswer>.NewConfig()
            .Map(dest => dest.Assessment, src => src.Assessment)
            .Map(dest => dest.Question, src => src.Question);

        TypeAdapterConfig<AssessmentQuestion, AssessmentQuestionDto>.NewConfig()
            .Map(dest => dest.Id, src => src.Id)
            .Map(dest => dest.Question, src => src.Question)
            .Map(dest => dest.AssessmentId, src => src.AssessmentId);
        
        TypeAdapterConfig<AssessmentQuestionDto, AssessmentQuestion>.NewConfig()
            .Map(dest => dest.Id, src => src.Id)
            .Map(dest => dest.Question, src => src.Question)
            .Map(dest => dest.AssessmentId, src => src.AssessmentId);




        // Avoid recursive/adverse navigation mapping on EF entities
        _ = TypeAdapterConfig<Risk, Risk>.NewConfig()
            .Ignore(dest => dest.CategoryNavigation!)
            .Ignore(dest => dest.SourceNavigation!)
            .Ignore(dest => dest.Mitigation!)
            .Ignore(dest => dest.Mitigations)
            .Ignore(dest => dest.Comments)
            .Ignore(dest => dest.MgmtReviews)
            .Ignore(dest => dest.Entities)
            .Ignore(dest => dest.RiskCatalogs)
            .Ignore(dest => dest.Vulnerabilities)
            .Ignore(dest => dest.IncidentResponsePlan!)
            // Stage 9.1: the chain is written only through RiskChainService and the legacy mirror. A
            // risk adapted onto a tracked one must not carry an (always empty) link list with it.
            .Ignore(dest => dest.ChainLinks);

        // A vulnerability adapted onto a tracked one is a scalar edit. Its collections are cyclic through EF
        // fixup (Actions -> NrAction.Vulnerabilities -> Vulnerability, CommentsNavigation -> Comment.Vulnerability,
        // FixRequests -> FixRequest.Vulnerability) and Mapster recursed along them until the stack overflowed,
        // aborting the API process. They are written through their own operations (AddAction, comments, fix
        // requests, AssociateRisks), never by an edit of the vulnerability, so the tracked ones stay as they are.
        _ = TypeAdapterConfig<Vulnerability, Vulnerability>.NewConfig()
            .Ignore(dest => dest.Actions)
            .Ignore(dest => dest.CommentsNavigation)
            .Ignore(dest => dest.FixRequests);

        _ = TypeAdapterConfig<Category, Category>.NewConfig()
            .Ignore(dest => dest.Risks);

        _ = TypeAdapterConfig<Source, Source>.NewConfig()
            .Ignore(dest => dest.Risks);
    }
}
