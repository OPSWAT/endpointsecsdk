///////////////////////////////////////////////////////////////////////////////////////////////
///  Sample Code for Acme Scanner
///  Reference Implementation using OPSWAT Endpoint SDK Patch and Vulnerability Modules
///  
///  Created by Chris Seiler
///  OPSWAT OEM Solutions Architect
///////////////////////////////////////////////////////////////////////////////////////////////
namespace VAPMAdapter.OESIS.POCO
{

    public class Product
    {
        public string signatureId;
        public string name;
        public string vendor;

        // "opswat" or "winget": which source DetectProducts found the product in.
        public string dataSource = "opswat";
        public VersionDetail versionDetail;
    }
}
