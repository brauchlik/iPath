using iPath.Domain.Communities;
using iPath.Domain.Groups;

namespace iPath.Application.CaseAssist;

public enum AssistState
{
    On,

    // The system or the group has it off.
    Off,

    // No usable provider is chosen or configured.
    NoProvider,

    // The chosen provider is outside the organisation's network and "Allow external AI providers" is off.
    ExternalNotAllowed,
}

// The one rule for "may this group use case assist now, and with which provider": the group's wizard flag (GroupDto.caseAssist) and the endpoint use it.
public static class CaseAssistPolicy
{
    public static (AssistState State, string? Provider) Resolve(SystemSettings? system, Group group, ICaseAssistModels models)
    {
        if (system is not { CaseAssistEnabled: true } || !group.CaseAssist)
        {
            return (AssistState.Off, null);
        }

        var name = group.CaseAssistModel ?? system.CaseAssistModel ?? models.DefaultProvider;
        var provider = models.Usable.FirstOrDefault(p => p.Name == name);
        if (provider is null)
        {
            return (AssistState.NoProvider, null);
        }

        return provider.External && !system.AllowExternalAi ? (AssistState.ExternalNotAllowed, provider.Name) : (AssistState.On, provider.Name);
    }
}
