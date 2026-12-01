using System.Globalization;
using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Platform.Admin.Components.Config;
using Platform.Admin.Services;

namespace Platform.Admin.Tests;

public sealed class TenantConfigEditorTests : BunitContext
{
    private static readonly Guid Alpha = Guid.Parse("00000000-0000-0000-0000-00000000000a");
    private static readonly Guid Beta = Guid.Parse("00000000-0000-0000-0000-00000000000b");

    private readonly FakeSource _source = new();

    public TenantConfigEditorTests()
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
        Services.AddLocalization(o => o.ResourcesPath = "Resources");
        Services.AddSingleton<ITenantConfigSource>(_source);
        JSInterop.Mode = JSRuntimeMode.Strict;
    }

    private IRenderedComponent<TenantConfigEditor> RenderEditor() => Render<TenantConfigEditor>();

    [Fact]
    public void Shows_the_empty_state_until_a_tenant_is_selected()
    {
        var editor = RenderEditor();

        editor.Find("[data-testid=empty-state]").TextContent.Should().Contain("No tenant selected");
        editor.FindAll("[data-testid=detail]").Should().BeEmpty();
    }

    [Fact]
    public void Shows_a_message_when_there_are_no_tenants()
    {
        _source.Tenants.Clear();

        var editor = RenderEditor();

        editor.Find("[data-testid=no-tenants]").Should().NotBeNull();
        editor.Find("[data-testid=empty-state]").Should().NotBeNull();
    }

    [Fact]
    public void Search_without_matches_shows_an_empty_result_state()
    {
        var editor = RenderEditor();

        editor.Find("[data-testid=search]").Input("zzz");

        editor.Find("[data-testid=no-match]").TextContent.Should().Contain("zzz");
        editor.FindAll("button.item").Should().BeEmpty();
    }

    [Fact]
    public void Long_lists_render_at_most_the_cap_and_search_still_reaches_every_tenant()
    {
        _source.Tenants.Clear();
        for (var i = 1; i <= TenantConfigEditor.MaxListed + 50; i++)
        {
            _source.Tenants.Add(new(Guid.NewGuid(), $"Shop {i:D4}", true, DateTimeOffset.UnixEpoch, 1, false));
        }

        var editor = RenderEditor();

        editor.FindAll("button.item").Should().HaveCount(TenantConfigEditor.MaxListed);
        editor.Find("[data-testid=list-capped]").TextContent.Should().Contain("250");
        editor.Find("[data-testid=progress]").TextContent.Should().Be("250 of 250 configured", "the progress counts every tenant, not only the rendered ones");

        editor.Find("[data-testid=search]").Input("Shop 0249");

        editor.FindAll("button.item").Should().ContainSingle().Which.TextContent.Should().Contain("Shop 0249");
        editor.FindAll("[data-testid=list-capped]").Should().BeEmpty();
    }

    [Fact]
    public void Search_filters_the_list_and_progress_counts_configured_tenants()
    {
        var editor = RenderEditor();

        editor.Find("[data-testid=progress]").TextContent.Should().Be("1 of 2 configured");
        editor.Find("[data-testid=search]").Input("bet");
        editor.FindAll("button.item").Should().ContainSingle().Which.TextContent.Should().Contain("Beta");
    }

    [Fact]
    public void Selecting_a_tenant_shows_its_card_without_any_secret_and_starts_clean()
    {
        var editor = RenderEditor();

        editor.Find($"[data-testid=tenant-{Alpha}]").Click();

        editor.Find("[data-testid=detail]").TextContent.Should().Contain("Alpha");
        editor.Find("[data-testid=merchant-mockpay-a]").GetAttribute("value").Should().Be("MA-1");
        editor.Markup.Should().NotContain("stored-secret");
        editor.Find("[data-testid=save]").HasAttribute("disabled").Should().BeTrue();
        editor.FindAll("[data-testid=badge-unsaved]").Should().BeEmpty();
    }

    [Fact]
    public void Editing_marks_the_form_dirty_and_discard_restores_it()
    {
        var editor = RenderEditor();
        editor.Find($"[data-testid=tenant-{Alpha}]").Click();

        editor.Find("[data-testid=merchant-mockpay-a]").Input("MA-2");

        editor.Find("[data-testid=badge-unsaved]").Should().NotBeNull();
        editor.Find("[data-testid=save]").HasAttribute("disabled").Should().BeFalse();

        editor.Find("[data-testid=discard]").Click();

        editor.FindAll("[data-testid=badge-unsaved]").Should().BeEmpty();
        editor.Find("[data-testid=merchant-mockpay-a]").GetAttribute("value").Should().Be("MA-1");
    }

    [Fact]
    public void Changing_a_value_back_to_the_original_is_not_dirty()
    {
        var editor = RenderEditor();
        editor.Find($"[data-testid=tenant-{Alpha}]").Click();

        editor.Find("[data-testid=merchant-mockpay-a]").Input("MA-2");
        editor.Find("[data-testid=merchant-mockpay-a]").Input("MA-1");

        editor.FindAll("[data-testid=badge-unsaved]").Should().BeEmpty();
    }

    [Fact]
    public void Toggle_is_tracked_and_save_sends_the_edit_with_blank_secret_meaning_keep()
    {
        var editor = RenderEditor();
        editor.Find($"[data-testid=tenant-{Alpha}]").Click();

        editor.Find("[data-testid=enabled-mockpay-a]").Change(false);
        editor.Find("[data-testid=badge-unsaved]").Should().NotBeNull();
        editor.Find("[data-testid=save]").Click();

        var (tenantId, edit) = _source.Saved.Should().ContainSingle().Subject;
        tenantId.Should().Be(Alpha);
        var account = edit.Accounts.Single(a => a.Provider == "mockpay-a");
        account.IsEnabled.Should().BeFalse();
        account.NewSecret.Should().BeNullOrEmpty();
        editor.WaitForElement("[data-testid=saved]");
        editor.FindAll("[data-testid=badge-unsaved]").Should().BeEmpty();
    }

    [Fact]
    public void Navigation_away_with_unsaved_changes_is_blocked_when_the_user_cancels()
    {
        var confirm = JSInterop.Setup<bool>("confirm", _ => true);
        confirm.SetResult(false);
        var navigation = Services.GetRequiredService<NavigationManager>();
        var editor = RenderEditor();
        editor.Find($"[data-testid=tenant-{Alpha}]").Click();
        editor.Find("[data-testid=merchant-mockpay-a]").Input("MA-2");
        var before = navigation.Uri;

        navigation.NavigateTo("/payments");

        navigation.Uri.Should().Be(before);
        confirm.Invocations.Should().ContainSingle();
    }

    [Fact]
    public void Navigation_proceeds_when_the_user_confirms_or_nothing_changed()
    {
        JSInterop.Setup<bool>("confirm", _ => true).SetResult(true);
        var navigation = Services.GetRequiredService<NavigationManager>();
        var editor = RenderEditor();
        editor.Find($"[data-testid=tenant-{Alpha}]").Click();

        navigation.NavigateTo("/tenants");
        navigation.Uri.Should().EndWith("/tenants");

        editor.Find("[data-testid=merchant-mockpay-a]").Input("MA-2");
        navigation.NavigateTo("/payments");
        navigation.Uri.Should().EndWith("/payments");
    }

    [Fact]
    public void Switching_tenant_with_unsaved_changes_keeps_the_current_one_if_cancelled()
    {
        JSInterop.Setup<bool>("confirm", _ => true).SetResult(false);
        var editor = RenderEditor();
        editor.Find($"[data-testid=tenant-{Alpha}]").Click();
        editor.Find("[data-testid=merchant-mockpay-a]").Input("MA-2");

        editor.Find($"[data-testid=tenant-{Beta}]").Click();

        editor.Find("[data-testid=detail]").TextContent.Should().Contain("Alpha");
        editor.Find("[data-testid=merchant-mockpay-a]").GetAttribute("value").Should().Be("MA-2");
    }

    [Fact]
    public void Viewers_get_a_read_only_form()
    {
        _source.CanEdit = false;
        var editor = RenderEditor();
        editor.Find($"[data-testid=tenant-{Alpha}]").Click();

        editor.FindAll("fieldset").Should().OnlyContain(f => f.HasAttribute("disabled"));
        editor.Find("[data-testid=save]").HasAttribute("disabled").Should().BeTrue();
    }

    [Fact]
    public void Save_errors_are_shown_and_the_form_stays_dirty()
    {
        _source.SaveError = new ArgumentException("mockpay-b: merchant id is required (max 64).");
        var editor = RenderEditor();
        editor.Find($"[data-testid=tenant-{Alpha}]").Click();
        editor.Find("[data-testid=merchant-mockpay-a]").Input("MA-9");

        editor.Find("[data-testid=save]").Click();

        editor.Find("[role=alert]").TextContent.Should().Contain("merchant id is required");
        editor.Find("[data-testid=badge-unsaved]").Should().NotBeNull();
    }

    private sealed class FakeSource : ITenantConfigSource
    {
        public List<TenantRow> Tenants { get; } =
        [
            new(Alpha, "Alpha", true, DateTimeOffset.UnixEpoch, 1, false),
            new(Beta, "Beta", true, DateTimeOffset.UnixEpoch, 0, false),
        ];

        public bool CanEdit { get; set; } = true;

        public Exception? SaveError { get; set; }

        public List<(Guid, TenantConfigEdit)> Saved { get; } = [];

        public IReadOnlyList<string> Providers => ["mockpay-a", "mockpay-b"];

        public Task<bool> CanEditAsync() => Task.FromResult(CanEdit);

        public Task<IReadOnlyList<TenantRow>> ListAsync() => Task.FromResult<IReadOnlyList<TenantRow>>(Tenants.ToList());

        public Task<TenantConfigView?> LoadAsync(Guid tenantId) => Task.FromResult<TenantConfigView?>(
            tenantId == Alpha
                ? new TenantConfigView(Alpha, "Alpha", null, false, [new ProviderAccountView("mockpay-a", "MA-1", true, true)])
                : new TenantConfigView(Beta, "Beta", null, false, []));

        public Task SaveAsync(Guid tenantId, TenantConfigEdit edit)
        {
            if (SaveError is not null)
            {
                throw SaveError;
            }

            Saved.Add((tenantId, edit));
            return Task.CompletedTask;
        }
    }
}
