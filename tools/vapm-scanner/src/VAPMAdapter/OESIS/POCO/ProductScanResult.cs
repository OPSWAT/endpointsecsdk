///////////////////////////////////////////////////////////////////////////////////////////////
///  Sample Code for Acme Scanner
///  Reference Implementation using OPSWAT Endpoint SDK Patch and Vulnerability Modules
///  
///  Created by Chris Seiler
///  OPSWAT OEM Solutions Architect
///////////////////////////////////////////////////////////////////////////////////////////////

using System.Collections.Generic;

namespace VAPMAdapter.OESIS.POCO
{
    public class ProductScanResult
    {
        public Product product;
        public List<CVEDetail> cveDetailList;
        public PatchLevelDetail patchLevelDetail;
        public List<InstallerDetail> installDetail;
        public string cveJson;

        // The key of this result in the scan results: the signature id, or for a product
        // without one (some WinGet-sourced products) a key made from its name.
        public string key;

        // False when the SDK could not answer for this product. Such a product is still listed,
        // as "Not assessed": that is not the same as up to date, or as having no CVEs.
        public bool patchLevelAssessed = true;
        public bool cvesAssessed = true;
    }
}
