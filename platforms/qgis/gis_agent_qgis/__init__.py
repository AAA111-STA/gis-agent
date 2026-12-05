def classFactory(iface):
    from .plugin import GisAgentPlugin

    return GisAgentPlugin(iface)
