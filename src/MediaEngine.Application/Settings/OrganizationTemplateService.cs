using MediaEngine.Domain.Contracts;
using MediaEngine.Ingestion.Contracts;
using Microsoft.Extensions.Options;
using OrganizationTemplateResponse = MediaEngine.Contracts.Settings.OrganizationTemplateDto;
using UpdateOrganizationTemplateRequest = MediaEngine.Contracts.Settings.UpdateOrganizationTemplateRequest;

namespace MediaEngine.Application.Settings;

/// <summary>The file organization templates (the default and one per media type): reading them, previewing an edit and saving it.</summary>
internal sealed class OrganizationTemplateService(
    IConfigurationLoader configLoader,
    IOptions<MediaEngine.Ingestion.Models.IngestionOptions> ingestionOpts,
    IFileOrganizer organizer)
{
    public OrganizationTemplateResponse Get()
    {
        var core = configLoader.LoadCore();
        string template = !string.IsNullOrWhiteSpace(core.OrganizationTemplate)
            ? core.OrganizationTemplate
            : ingestionOpts.Value.OrganizationTemplate;

        string? preview = organizer.ValidateTemplate(template, out _);

        return new OrganizationTemplateResponse
        {
            Template = template,
            Preview = preview,
            Templates = core.OrganizationTemplates,
        };
    }

    public SettingsOutcome<OrganizationTemplateResponse> Preview(UpdateOrganizationTemplateRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Template))
        {
            return SettingsOutcome.BadRequest("Template cannot be empty.");
        }

        var kind = request.Templates is { Count: 1 } perType && perType.First().Value == request.Template
            ? perType.First().Key : null;
        string? preview = organizer.ValidateTemplate(request.Template, kind, out var error);
        if (preview is null)
        {
            return SettingsOutcome.BadRequest(error ?? "Invalid template.");
        }

        var perTypeError = ValidatePerTypeTemplates(request);
        if (perTypeError is not null)
        {
            return SettingsOutcome.BadRequest(perTypeError);
        }

        return new OrganizationTemplateResponse
        {
            Template = request.Template,
            Preview = preview,
            Templates = request.Templates is null
                ? new Dictionary<string, string>()
                : new Dictionary<string, string>(request.Templates, StringComparer.OrdinalIgnoreCase),
        };
    }

    public SettingsOutcome<OrganizationTemplateResponse> Save(UpdateOrganizationTemplateRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Template))
        {
            return SettingsOutcome.BadRequest("Template cannot be empty.");
        }

        string? preview = organizer.ValidateTemplate(request.Template, out var error);
        if (preview is null)
        {
            return SettingsOutcome.BadRequest(error ?? "Invalid template.");
        }

        // Validate per-media-type templates if provided.
        var perTypeError = ValidatePerTypeTemplates(request);
        if (perTypeError is not null)
        {
            return SettingsOutcome.BadRequest(perTypeError);
        }

        var core = configLoader.LoadCore();
        core.OrganizationTemplate = request.Template;
        if (request.Templates is not null)
        {
            core.OrganizationTemplates = new Dictionary<string, string>(request.Templates, StringComparer.OrdinalIgnoreCase);
        }

        configLoader.SaveCore(core);

        return new OrganizationTemplateResponse
        {
            Template = request.Template,
            Preview = preview,
            Templates = core.OrganizationTemplates,
        };
    }

    private string? ValidatePerTypeTemplates(UpdateOrganizationTemplateRequest request)
    {
        if (request.Templates is null)
        {
            return null;
        }

        foreach (var (key, tmpl) in request.Templates)
        {
            if (string.IsNullOrWhiteSpace(tmpl))
            {
                continue;
            }

            string? typePreview = organizer.ValidateTemplate(tmpl, out var typeError);
            if (typePreview is null)
            {
                return $"Invalid template for '{key}': {typeError}";
            }
        }

        return null;
    }
}
