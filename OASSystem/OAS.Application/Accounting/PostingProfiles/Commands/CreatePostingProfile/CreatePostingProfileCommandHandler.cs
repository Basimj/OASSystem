using MediatR;
using OAS.Application.Abstractions.Persistence;
using OAS.Application.Accounting.PostingProfiles.Mapping;
using OAS.Application.Common.Exceptions;
using OAS.Domain.Accounting.Entities;

namespace OAS.Application.Accounting.PostingProfiles.Commands.CreatePostingProfile;

public sealed class CreatePostingProfileCommandHandler(
    IRepository<PostingProfile, Guid> repository,
    IReadRepository<Account, Guid> accountRepository,
    PostingProfileMapper mapper,
    IRepository<AccountingSettings, Guid> settings,
    PostingRoleMappingGuard mappingGuard)
    : IRequestHandler<CreatePostingProfileCommand, PostingProfile>
{
    public async Task<PostingProfile> Handle(
        CreatePostingProfileCommand request,
        CancellationToken cancellationToken)
    {
        if (request.Data.IsActive)
            throw new ConflictException("posting_profile_activate_separately",
                "يُنشأ ملف الترحيل معطلاً. احفظه وراجع قواعده، ثم فعّله بإجراء مستقل.");

        var config = await AccountingRoleAccountPolicy.LockSettingsAsync(settings, cancellationToken);
        var inherited = await AccountingRoleAccountPolicy.ResolveAsync(config, request.Data.Module, request.Data.DocumentType, false, accountRepository, cancellationToken, mappingGuard);
        AccountingRoleAccountPolicy.RejectOverrides(request.Data.Lines, inherited);
        var entity = mapper.Create(request.Data with { Lines = inherited });

        // Root invariant: there may be only one active profile for the same
        // Module + DocumentType scope. Historical profiles are kept inactive.
        await PostingProfileActivationPolicy.DeactivateCompetingProfilesAsync(
            repository,
            currentProfileId: null,
            entity.Module,
            entity.DocumentType,
            entity.IsActive,
            cancellationToken);

        await repository.AddAsync(entity, cancellationToken);
        return entity;
    }

}
