using ChatClient.Domain.Models;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace ChatClient.Api.Services.Seed;

/// <summary>Recognizes exact shipped demonstration definitions from the previous catalog.
/// Dates are excluded; edited instructions, bindings, model or provider settings never match.
/// </summary>
internal static class DemoAgentCatalogMigration
{
    private static readonly HashSet<string> Retired = new(StringComparer.Ordinal)
    {
        "1FDECB357C669E122F879DFCC86BE95E268BC8AE855BCCF628E0C7D8BDEE5831", // Translators/Russian ↔ English
        "20011BCAADF5E4DF7E86BB641C30EB5213906F68713A0EFDADDC54D308B05073", // Translators/Spanish ↔ Russian
        "6735099BF077058C5DD60A57324B0C208C0AECBFDFFB0D02A8F69CE184056EAC", // Programming/Rust Specialist
        "693DCD303B8F8E3D1C54A218CAB1C7F2259501EF11CF9F6F5D8AE4696E6876EE", // Everyday/Professional Chef
        "94B5FC7095093B759E3001E2612AE701C7EBFDACB9E3F5511C43EE414EE5162A", // Specialists/Russian Literary Advisor
        "48255261FADE60B1B65A11C65E65D1299280170E4D66E65671E78BFF62D7C7FA", // Everyday/Travel Guide
        "6685F6A27A27DB0966FD11F1F72749EB82F8CD3C089631B225D60EE2CE0A31ED", // Everyday/Fitness Trainer
        "48F0669F0195B838D157ACFC4B373F126DB601ED59E63E5584236E82E6AB24F2", // Specialists/Image Description Expert
        "EC6B1429C4A92016FFE9C00760848BEC3C545C2B8EA9EBB29B118BC6F5D660D0", // Philosophers/Jeremy Bentham
        "8A31EEFC1A1497EA98AB622153B13BC8BDC06AC00656E9AE6B994F8E9470A421", // Philosophers/John Stuart Mill
        "C20D9984995CB1F521B7E5A985E0A1CE5238A48DF9073B8EA1AE2E6C7967010A", // Specialists/Debate Referee and Negotiation Coach
        "1A53DF96D105E2523B8C658B0397186CA3F819C2C40D46FF42F1059AF510E6B9", // Software Architects/Robert C. Martin (Uncle Bob)
        "80723F66371017DCACEDE6821DEA40C62E962D83321720A7A290226C4028A8A3", // Software Architects/Joe Armstrong
        "FD4F893580B255D37A53413043D154BD99825439D056C8EEA4C292DBB20933B3", // Software Architects/Eric Evans
        "E13586895AE2FC100C29701264DB2DAA6720D5B483FE4A8A1ED0E7CE6E692428", // Software Architects/David Heinemeier Hansson
        "4683300C5DA8598E98CD24EBC8FB030F82E4EACEA43A66DD4A429B053644E656", // Everyday/DGT
        "856A373FDA66675EA7863BF37BC4E703B63A0F65BECF86B7E8E56706025C01FA", // Fallback assistant
        "4C824193454A8F2B8CEE685E8C74D177CFB79FDE9A3D65EB9AAF997FE69F0A23", // Fallback code
        "A557B5517111810D8D58D5B817CF4C3574E47E3A929BA0333A8C50E308DE6A4A", // Fallback code with README
    };

    private static readonly HashSet<string> Revised = new(StringComparer.Ordinal)
    {
        "71A624EE3A6700C0889C08EA0C824ED5CCB7B5B0C9C80E8531828E18101547D4", // Programming/C# Code Assistant
        "1D36B9861003AF5939E9DAB986876090E91FA5E9A844EDF3C4E8B959C2E7C598", // Programming/C# Code Assistant with README
        "0CEC25318A52A371ED709479FB40747A24BEA0159454BC9D695A4FEE47F4E9E4", // Philosophers/Immanuel Kant
        "09DC7CD31C41FEA8EF20713090BCD5B456583B99F79C5964D9CBC7F726D01BBD", // Philosophers/Friedrich Nietzsche
        "56318899D1339EB0024947F32B24B73652718D7A726DAAEE9FC1963F1E2E96D6", // Philosophers/Diogenes
        "6CD722B7C899ECA97951661385F6E09354D0108872A58C092B0C84CE7DE80C58", // Demos/Factory/Coordinator
        "19AC029916F874E58468A96625192E3A872A670B2C65A86F73E9B9A60ADB1C03", // Demos/Factory/Planner
        "3A7FCCEC1290E9910EB1A3D264D63FEAFC5607EF1A2506323D2BAD369EA318D9", // Demos/Factory/Worker
        "315E52E05571E6A516743087A93AB4E57FA2706A4B443B801FAF26D4C47C39BD", // Demos/Factory/Reviewer
    };

    // Historical hashes describe the old serialized contract. New defaults must
    // not invalidate them; an explicit opt-in or model choice is a customization.
    private static readonly JsonSerializerOptions HistoricalJson = new()
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver
        {
            Modifiers =
            {
                type =>
                {
                    if (type.Type != typeof(AgentTemplateDefinition))
                        return;
                    foreach (var property in type.Properties.Where(p =>
                                 p.Name is nameof(AgentModelBase.EnableDynamicToolSelection) or nameof(AgentModelBase.DynamicToolEmbeddingModel)).ToArray())
                        type.Properties.Remove(property);
                }
            }
        }
    };

    internal static string Fingerprint(AgentTemplateDefinition value)
    {
        var copy = value.Clone();
        copy.CreatedAt = default;
        copy.UpdatedAt = default;
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(copy, HistoricalJson)));
    }

    private static bool HasDefaultToolSelection(AgentTemplateDefinition value) =>
        !value.EnableDynamicToolSelection && value.DynamicToolEmbeddingModel == "multilingual-e5-small";

    internal static bool IsRetired(AgentTemplateDefinition value) => HasDefaultToolSelection(value) && Retired.Contains(Fingerprint(value));
    internal static bool IsRevised(AgentTemplateDefinition value) => HasDefaultToolSelection(value) && Revised.Contains(Fingerprint(value));
}
