using MediatR;
using OAS.Application.Abstractions.Persistence;
using OAS.Application.Abstractions.Persistence.Specifications;
using OAS.Application.Accounting.PostingProfiles.Mapping;
using OAS.Application.Common.Exceptions;
using OAS.Domain.Accounting.Entities;

namespace OAS.Application.Accounting.PostingProfiles.Commands.UpdatePostingProfile;

public sealed class UpdatePostingProfileCommandHandler(
    IRepository<PostingProfile, Guid> repository,
    IRepository<PostingProfileLine, Guid> lineRepository,
    IReadRepository<Account, Guid> accountRepository,
    PostingProfileMapper mapper,
    IRepository<AccountingSettings, Guid> settings,
    PostingRoleMappingGuard mappingGuard)
    : IRequestHandler<UpdatePostingProfileCommand, PostingProfile>
{
    public async Task<PostingProfile> Handle(
        UpdatePostingProfileCommand request,
        CancellationToken cancellationToken)
    {
        var entity = await repository.GetForUpdateAsync(
            request.Id,
            cancellationToken);

        if (entity is null)
            throw new NotFoundException(nameof(PostingProfile), request.Id);

        if (!string.Equals(
                entity.Code,
                request.Data.Code.Trim(),
                StringComparison.OrdinalIgnoreCase))
        {
            throw new ConflictException(
                "accounting_posting_profile_code_immutable",
                "لا يمكن تغيير كود ملف الترحيل بعد الإنشاء.");
        }

        if (request.Data.IsActive != entity.IsActive)
            throw new ConflictException("posting_profile_activate_separately",
                "تغيير التفعيل يتطلب استخدام إجراء التفعيل أو التعطيل المستقل.");
        if (!string.Equals(entity.Module, request.Data.Module.Trim(), StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(entity.DocumentType, request.Data.DocumentType.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new ConflictException("posting_profile_scope_immutable",
                "لا يمكن تغيير وحدة ملف الترحيل أو نوع مستنده بعد إنشائه. أنشئ ملفاً جديداً للنطاق الآخر.");

        var requestedRowVersion = Convert.FromBase64String(request.Data.RowVersion);
        if (!entity.RowVersion.SequenceEqual(requestedRowVersion))
        {
            throw new ConcurrencyException(
                "تم تعديل ملف الترحيل بواسطة مستخدم آخر. أعد تحميله ثم حاول مرة أخرى.");
        }

        var config = await AccountingRoleAccountPolicy.LockSettingsAsync(settings, cancellationToken);
        var inherited = await AccountingRoleAccountPolicy.ResolveAsync(config, entity.Module, entity.DocumentType, entity.IsActive, accountRepository, cancellationToken, mappingGuard);
        AccountingRoleAccountPolicy.RejectOverrides(request.Data.Lines, inherited);
        mapper.Update(request.Data, entity);
        await AccountingRoleAccountPolicy.SynchronizeAsync(entity, inherited, lineRepository, cancellationToken);

        repository.Update(entity);
        return entity;
    }

}
