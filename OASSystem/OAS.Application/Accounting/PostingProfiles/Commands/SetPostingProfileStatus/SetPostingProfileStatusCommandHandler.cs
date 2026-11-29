using MediatR;
using OAS.Application.Abstractions.Persistence;
using OAS.Application.Abstractions.Persistence.Specifications;
using OAS.Application.Accounting.PostingProfiles;
using OAS.Application.Common.Exceptions;
using OAS.Domain.Accounting.Entities;

namespace OAS.Application.Accounting.PostingProfiles.Commands.SetPostingProfileStatus;

public sealed class SetPostingProfileStatusCommandHandler(
    IRepository<PostingProfile, Guid> repository,
    IRepository<PostingProfileLine, Guid> lineRepository,
    IReadRepository<Account, Guid> accountRepository,
    IRepository<AccountingSettings, Guid> settings,
    PostingRoleMappingGuard mappingGuard)
    : IRequestHandler<SetPostingProfileStatusCommand>
{
    public async Task Handle(
        SetPostingProfileStatusCommand request,
        CancellationToken cancellationToken)
    {
        var entity = await repository.GetForUpdateAsync(request.Id, cancellationToken);
        if (entity is null)
        {
            throw new NotFoundException(nameof(PostingProfile), request.Id);
        }

        var requestedRowVersion = Convert.FromBase64String(request.Request.RowVersion);
        if (!entity.RowVersion.SequenceEqual(requestedRowVersion))
        {
            throw new ConcurrencyException("The posting profile has been modified by another user.");
        }

        var config = await AccountingRoleAccountPolicy.LockSettingsAsync(settings, cancellationToken);
        if (request.Request.IsActive)
        {
            var inherited = await AccountingRoleAccountPolicy.ResolveAsync(config, entity.Module, entity.DocumentType, true, accountRepository, cancellationToken, mappingGuard);
            await AccountingRoleAccountPolicy.SynchronizeAsync(entity, inherited, lineRepository, cancellationToken);
        }

        await PostingProfileActivationPolicy.DeactivateCompetingProfilesAsync(
            repository,
            entity.Id,
            entity.Module,
            entity.DocumentType,
            request.Request.IsActive,
            cancellationToken);

        entity.SetActive(request.Request.IsActive);
        repository.Update(entity);
    }
}
