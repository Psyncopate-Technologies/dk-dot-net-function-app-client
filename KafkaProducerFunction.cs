using Azure.Core;
using Azure.Identity;
using Confluent.Kafka;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

public class KafkaProducerFunction
{
    private readonly ILogger _log;
    private readonly TokenCredential _cred;
    private readonly string _audienceClientId;

    public KafkaProducerFunction(ILoggerFactory loggerFactory)
    {
        _log = loggerFactory.CreateLogger<KafkaProducerFunction>();

        // The UAMI's client ID is the audience we ask Entra to issue the token for.
        // Same value goes into the Confluent pool's app_client_ids list.
        _audienceClientId = Environment
            .GetEnvironmentVariable("AzureManagedIdentityClientId")
            ?? throw new InvalidOperationException(
                "AzureManagedIdentityClientId is not set.");

        // ManagedIdentityCredential targets the specific UAMI assigned to the
        // Function App. DefaultAzureCredential is fine for local dev (it falls
        // back to az-cli / VS creds) but be explicit in prod.
        _cred = new ManagedIdentityCredential(_audienceClientId);
    }

    [Function("KafkaProducer")]
    public async Task Run([TimerTrigger("0 */5 * * * *")] TimerInfo timer)
    {
        var bootstrap      = Environment.GetEnvironmentVariable("BootstrapServers")!;
        var logicalCluster = Environment.GetEnvironmentVariable("LogicalCluster")!;
        var identityPool   = Environment.GetEnvironmentVariable("IdentityPoolId")!;
        var topic          = Environment.GetEnvironmentVariable("Topic")!;

        var producerCfg = new ProducerConfig
        {
            BootstrapServers = bootstrap,
            SecurityProtocol = SecurityProtocol.SaslSsl,
            SaslMechanism    = SaslMechanism.OAuthBearer,
        };

        void OnTokenRefresh(IClient client, string _)
        {
            // No client_secret. Identity is asserted by the Azure platform
            // itself via IMDS; this call returns a JWT signed by Entra.
            var token = _cred.GetToken(
                new TokenRequestContext(new[] { $"{_audienceClientId}/.default" }),
                CancellationToken.None);

            var extensions = new Dictionary<string, string>
            {
                ["logicalCluster"] = logicalCluster,
                ["identityPoolId"] = identityPool,
            };

            client.OAuthBearerSetToken(
                token.Token,
                token.ExpiresOn.ToUnixTimeMilliseconds(),
                principalName: "function-app",
                extensions);
        }

        using var producer = new ProducerBuilder<string, string>(producerCfg)
            .SetOAuthBearerTokenRefreshHandler(OnTokenRefresh)
            .Build();

        var dr = await producer.ProduceAsync(topic, new Message<string, string>
        {
            Key   = $"fn-{DateTime.UtcNow:O}",
            Value = "Hello from Pattern B (passwordless)."
        });
        producer.Flush(TimeSpan.FromSeconds(10));
        _log.LogInformation("Published to {Tpo}", dr.TopicPartitionOffset);
    }
}
