namespace Fabrik
{
    // Joining game can precede the next state transition after a disconnect.
    internal sealed class SteamSession
    {
        public bool ViaSteam { get; private set; }

        public void Feed(string line,string stateRole,string phase,bool transition)
        {
            if (transition && (phase=="Disconnected" || phase=="Closed" ||
                phase=="PreparedToHostGame" || phase=="CreatingGame")) ViaSteam=false;
            if (line.Contains(" Joining game "))
                ViaSteam=line.Contains(" Joining game STEAM ID:");
            else if (stateRole=="Server" && line.Contains("ServerRouter.cpp:") &&
                line.Contains("Replying to connectionRequest for address"))
                ViaSteam=line.Contains("STEAM ID:");
        }
    }
}
