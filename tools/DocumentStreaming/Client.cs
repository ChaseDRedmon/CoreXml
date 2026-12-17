using System.ServiceModel;

namespace DocumentStreaming;

[ServiceContract(Name = "Transfer", Namespace = Names.Service), XmlSerializerFormat]
public interface IClient
{
    [OperationContract(Action = Names.Upload, ReplyAction = Names.Upload + "Response")]
    Task<string> Upload(Stream content);

    [OperationContract(Action = Names.Download, ReplyAction = Names.Download + "Response")]
    Task<Stream> Download();
}

internal static class Client
{
    internal static async Task RunAsync(Trial trial, string url)
    {
        Case spec = trial.Spec;
        var binding = new BasicHttpBinding
        {
            TransferMode = TransferMode.Streamed,
            MaxBufferSize = Case.Buffer,
            MaxReceivedMessageSize = spec.ReceiveLimit(server: false),
            MessageEncoding = string.Equals(spec.Shape, "mtom", StringComparison.Ordinal) ? WSMessageEncoding.Mtom : WSMessageEncoding.Text,
            UseDefaultWebProxy = false,
            SendTimeout = TimeSpan.FromSeconds(20),
            OpenTimeout = TimeSpan.FromSeconds(10),
            CloseTimeout = TimeSpan.FromSeconds(5),
        };
        trial.TransferMode = binding.TransferMode.ToString();
        trial.Encoder = binding.MessageEncoding.ToString();
        using var factory = new ChannelFactory<IClient>(binding, new EndpointAddress(url));
        IClient proxy = factory.CreateChannel();
        var channel = (IClientChannel)proxy;
        try
        {
            await Transfer();
            trial.Signals[Slot.Warmed] = 1;
            trial.Signals.Require(Slot.Armed);
            trial.Begin();
            Task? abort = spec.Cancel ? Task.Run(() =>
            {
                trial.Signals.Require(Slot.Paused);
                Thread.Sleep(100);
                // Explicitly abort the client channel while the consumer is paused.
                // Release the local consumer as a separate cooperative cancellation.
                try { channel.Abort(); }
                finally { trial.Signals[Slot.Cancel] = 1; }
            }) : null;
            try
            {
                await Transfer();
                channel.Close();
            }
            catch (Exception error) when (spec.Cancel || spec.Quota)
            {
                trial.Record(error);
            }
            if (abort is not null) await abort;
        }
        finally
        {
            if (channel.State != CommunicationState.Closed) channel.Abort();
            trial.Signals[Slot.Finished] = 1;
        }

        async Task Transfer()
        {
            if (spec.Upload)
            {
                trial.Source = new PatternSource(trial);
                trial.Digest = await proxy.Upload(trial.Source);
            }
            else
            {
                await trial.ReadAsync(await proxy.Download());
            }
        }
    }
}
