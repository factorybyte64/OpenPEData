using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace OpenPEData.Online.S7CommPlus.Blocks;

/// <summary>
/// The networks of a code block (BodyDescription, attribute 2533). The CPU numbers the attribute parts in the order in
/// which the networks were created; the place in the program is the <c>NetPos</c> of the network.
/// </summary>
internal static class BlockNetworks
{
    /// <summary>Networks of all body parts in program order.</summary>
    public static List<XElement> Parse(IEnumerable<string> bodyXmls) => InProgramOrder(bodyXmls.SelectMany(SclRenderer.ParseNetworks));

    /// <summary>Sorts by <c>NetPos</c>; networks without one keep their order.</summary>
    public static List<XElement> InProgramOrder(IEnumerable<XElement> networks) =>
        networks.OrderBy(n => (int?)n.Attribute("NetPos") ?? 0).ToList();
}
