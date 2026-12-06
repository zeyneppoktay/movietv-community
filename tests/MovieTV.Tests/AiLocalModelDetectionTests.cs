using MovieTV.Web.Services.AI.Routing;

namespace MovieTV.Tests;

/// <summary>
/// The local provider (Ollama) uses an INSTALLED model: the configured one when present, otherwise the best small installed model, never a
/// reasoning, embedding or cloud model, and never anything that needs a download. When the server cannot be asked the configured model is
/// kept and the call's failure is handled and recorded like any other. Fake servers only; no network.
/// </summary>
public class AiLocalModelDetectionTests
{
    private static readonly RouteRequest Member = RouterRig.Request(AiDataClass.MemberDerived);

    // ------------------------------------------------------------------ the selection rule
    [Fact]
    public void A_configured_model_that_is_installed_is_used()
    {
        Assert.Equal(new[] { "llama3.2:3b" }, LocalModelChoice.Resolve(new[] { "llama3.2:3b" }, new[] { "granite3.3:2b", "llama3.2:3b" }));
        Assert.Equal(new[] { "granite3.3:2b" }, LocalModelChoice.Resolve(new[] { "granite3.3:2b" }, new[] { "granite3.3:2b" }));
    }

    [Fact]
    public void An_untagged_name_matches_the_latest_tag()
    {
        Assert.Equal(new[] { "mymodel" }, LocalModelChoice.Resolve(new[] { "mymodel" }, new[] { "mymodel:latest" }));
    }

    [Fact]
    public void A_missing_configured_model_falls_back_to_the_best_installed_small_model()
    {
        Assert.Equal(new[] { "granite3.3:2b" }, LocalModelChoice.Resolve(new[] { "not-installed:1b" }, new[] { "qwen3:4b", "llama3.2:3b", "granite3.3:2b" }));
        Assert.Equal(new[] { "llama3.2:3b" }, LocalModelChoice.Resolve(new[] { "granite3.3:2b" }, new[] { "qwen3:4b", "llama3.2:3b" }));
    }

    [Fact]
    public void Reasoning_embedding_and_cloud_models_are_never_chosen_automatically_and_nothing_means_nothing()
    {
        Assert.Empty(LocalModelChoice.Resolve(new[] { "granite3.3:2b" }, new[] { "qwen3:4b", "nomic-embed-text", "gpt-oss:120b-cloud", "x:cloud" }));
        Assert.Empty(LocalModelChoice.Resolve(new[] { "granite3.3:2b" }, Array.Empty<string>()));
        Assert.Empty(LocalModelChoice.Resolve(new[] { "model:cloud" }, new[] { "model:cloud" }));    // a cloud name is refused even when "installed"
    }

    // ------------------------------------------------------------------ the router
    [Fact]
    public async Task The_router_calls_the_installed_substitute_and_announces_it_once()
    {
        var local = new FakeLlm("ollama-local") { Installed = new[] { "qwen3:4b", "llama3.2:3b" } };
        var rig = RouterRig.Create(new Spec("ollama-local", local, Pool: AiPool.Local, Member: true, Models: new[] { "granite3.3:2b" }));

        var first = await rig.Router.RouteAsync(Member);
        Assert.True(first.Handled);
        Assert.Equal("llama3.2:3b", first.Model);                                   // the configured model is not installed, so the best installed one is used
        Assert.Equal("llama3.2:3b", local.Requests.Single().Model);
        await rig.Router.RouteAsync(RouterRig.Request(AiDataClass.MemberDerived, user: "second"));

        var events = rig.Drain().Events.Where(e => e.Kind == "model_substituted").ToList();
        Assert.Single(events);                                                      // announced once, not on every request
        Assert.Equal("ollama-local", events[0].ProviderId);
    }

    [Fact]
    public async Task With_no_suitable_model_installed_the_local_provider_is_skipped_without_calling_it_and_the_event_says_so()
    {
        var local = new FakeLlm("ollama-local") { Installed = new[] { "qwen3:4b", "nomic-embed-text" } };
        var rig = RouterRig.Create(new Spec("ollama-local", local, Pool: AiPool.Local, Member: true, Models: new[] { "granite3.3:2b" }));

        var result = await rig.Router.RouteAsync(Member);
        Assert.False(result.Handled);                                               // the caller then serves the labelled Mock
        Assert.Equal(0, local.Calls);
        Assert.Contains(rig.Drain().Events, e => e.Kind == "no_installed_model" && e.ProviderId == "ollama-local");
    }

    [Fact]
    public async Task When_the_server_cannot_be_asked_the_configured_model_is_still_tried_and_its_failure_is_handled()
    {
        var local = new FakeLlm("ollama-local") { Installed = null }.Throws(LlmFailureKind.Unavailable);
        var rig = RouterRig.Create(new Spec("ollama-local", local, Pool: AiPool.Local, Member: true, Models: new[] { "granite3.3:2b" }));

        var result = await rig.Router.RouteAsync(Member);
        Assert.False(result.Handled);
        Assert.Equal("granite3.3:2b", local.Requests.Single().Model);               // no detection possible: the configured model was attempted
        Assert.Contains(rig.Drain().Usage, u => u.Gateway == "ollama-local" && u.Outcome == "unavailable");
    }

    [Fact]
    public async Task The_installed_list_is_cached_for_a_short_time_and_refreshed_after_it()
    {
        var local = new FakeLlm("ollama-local") { Installed = new[] { "granite3.3:2b" } };
        var rig = RouterRig.Create(new Spec("ollama-local", local, Pool: AiPool.Local, Member: true, Models: new[] { "granite3.3:2b" }));
        Assert.Equal("granite3.3:2b", (await rig.Router.RouteAsync(Member)).Model);

        local.Installed = new[] { "llama3.2:3b" };                                  // the user removed the model meanwhile
        Assert.Equal("granite3.3:2b", (await rig.Router.RouteAsync(RouterRig.Request(AiDataClass.MemberDerived, user: "x"))).Model);   // still inside the cache window
        rig.Time.Advance(TimeSpan.FromSeconds(31));
        Assert.Equal("llama3.2:3b", (await rig.Router.RouteAsync(RouterRig.Request(AiDataClass.MemberDerived, user: "y"))).Model);
    }
}
