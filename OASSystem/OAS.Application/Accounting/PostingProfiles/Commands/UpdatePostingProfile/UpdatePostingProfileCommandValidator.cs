using FluentValidation;
using OAS.Contracts.Accounting.PostingProfiles;
using OAS.Application.Accounting.PostingProfiles;

namespace OAS.Application.Accounting.PostingProfiles.Commands.UpdatePostingProfile;

public sealed class UpdatePostingProfileCommandValidator
    : AbstractValidator<UpdatePostingProfileCommand>
{
    public UpdatePostingProfileCommandValidator()
    {
        RuleFor(x => x.Id)
            .NotEmpty()
            .WithErrorCode("posting_profile_id_required");

        RuleFor(x => x.Data.Code)
            .NotEmpty()
            .WithErrorCode("posting_profile_code_required")
            .MaximumLength(40)
            .WithErrorCode("posting_profile_code_max_length");

        RuleFor(x => x.Data.Name)
            .NotEmpty()
            .WithErrorCode("posting_profile_name_required")
            .MaximumLength(150)
            .WithErrorCode("posting_profile_name_max_length");

        RuleFor(x => x.Data.Module)
            .NotEmpty()
            .WithErrorCode("posting_profile_module_required")
            .MaximumLength(50)
            .WithErrorCode("posting_profile_module_max_length");

        RuleFor(x => x.Data.DocumentType)
            .NotEmpty()
            .WithErrorCode("posting_profile_document_type_required")
            .MaximumLength(50)
            .WithErrorCode("posting_profile_document_type_max_length");

        RuleFor(x => x.Data.RowVersion)
            .NotEmpty()
            .WithErrorCode("row_version_required");

        RuleFor(x => x.Data)
            .Must(data => !string.IsNullOrWhiteSpace(data.Module) && !string.IsNullOrWhiteSpace(data.DocumentType) &&
                AccountingRoleAccountPolicy.Roles(data.Module, data.DocumentType).Count > 0)
            .WithMessage("نوع المستند غير مدعوم في ملفات الترحيل.");
    }

}
