using System;
using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using FluentAssertions;
using Stow.Server.Local;
using Xunit;

namespace Stow.Server.IntegrationTests;

public sealed class ParallelInstancesTests
{
    [Fact]
    public async Task ParallelInstances_IndependentAndContentionFree_R6_2_G2()
    {
        const int instanceCount = 8;
        var instances = new List<StowLocal>();

        try
        {
            // Start N parallel instances concurrently
            var tasks = new Task<StowLocal>[instanceCount];
            for (int i = 0; i < instanceCount; i++)
            {
                tasks[i] = StowLocal.StartAsync();
            }

            var results = await Task.WhenAll(tasks);
            instances.AddRange(results);

            // Assert each instance has its own unique API URI and works independently
            var uris = new HashSet<string>();
            foreach (var instance in instances)
            {
                uris.Add(instance.ApiUri.ToString()).Should().BeTrue();

                var client = instance.CreateClient();
                var res = await client.GetAsync("/health/live");
                res.StatusCode.Should().Be(HttpStatusCode.OK);
            }
        }
        finally
        {
            foreach (var instance in instances)
            {
                await instance.DisposeAsync();
            }
        }
    }
}
