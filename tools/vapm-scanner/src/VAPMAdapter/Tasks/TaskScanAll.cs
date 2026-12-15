///////////////////////////////////////////////////////////////////////////////////////////////
///  Sample Code for Acme Scanner
///  Reference Implementation using OPSWAT Endpoint SDK Patch and Vulnerability Modules
///  
///  Created by Chris Seiler
///  OPSWAT OEM Solutions Architect
///////////////////////////////////////////////////////////////////////////////////////////////

using VAPMAdapater.Log;
using VAPMAdapter.OESIS;
using System.Collections.Generic;
using System;
using VAPMAdapter.OESIS.POCO;
using VAPMAdapter.Catalog;
using VAPMAdapater;

namespace VAPMAdapter.Tasks
{
    /// <summary>
    /// Represents a class to scan for vulnerabilities, patch levels, and installation details of products using the OESIS Framework.
    /// </summary>
    public class TaskScanAll
    {

        /// <summary>
        /// Retrieves a list of vulnerabilities for a product and assigns the CVE JSON as an output parameter.
        /// </summary>
        /// <param name="product">The product to scan for vulnerabilities.</param>
        /// <param name="cveJSON">Out parameter to hold the JSON string containing CVE details.</param>
        /// <returns>A list of CVEDetail objects representing the vulnerabilities found.</returns>
        private static List<CVEDetail> GetVulnerabilities(Product product, out string cveJSON)
        {
            // Retrieve vulnerability detection string for the product.
            string detectString = OESISPipe.GetProductVulnerability(product.signatureId);

            // Parse the detection string into CVEDetail objects.
            List<CVEDetail> result = OESISUtil.GetCVEDetailList(product, detectString);

            // Log the product signature ID, name, and number of vulnerabilities found.
            Logger.Log("{0, 5} {1,-50} {2,-10}", product.signatureId, product.name, result.Count);

            // Assign the detectstring as an outputparameter
            cveJSON = detectString;

            return result;
        }

        /// <summary>
        /// Retrieves the patch level details for a product.
        /// </summary>
        /// <param name="product">The product to retrieve patch level details for.</param>
        /// <returns>The PatchLevelDetail object containing the patch level information.</returns>
        private static PatchLevelDetail GetPatchLevel(Product product)
        {
            // Retrieve patch level detection string for the product.
            string patchString = OESISPipe.GetProductPatchLevel(product.signatureId);

            // Parse the patch level string into PatchLevelDetail object.
            PatchLevelDetail result = OESISUtil.GetPatchLevelDetail(patchString);

            // Log the patch level details
            Logger.Log("{0, 5} {1,-50} {2,-10}", "PatchLevel", product.name, result.isLatest);
            return result;
        }

        /// <summary>
        /// Retrieves the version details for a product.
        /// </summary>
        /// <param name="product">The product to retrieve version details for.</param>
        /// <returns>The VersionDetail object containing the version information.</returns>
        private static VersionDetail GetVersion(Product product)
        {
            // Retrieve version detection string for the product.
            string versionString = OESISPipe.GetProductVersion(product.signatureId);

            // Parse the version string into VersionDetail object.
            VersionDetail result = OESISUtil.GetVersionDetail(versionString);
            return result;
        }

        /// <summary>
        /// Retrieves a list of installer details for a product during a scan.
        /// </summary>
        /// <param name="product">The product to retrieve installer details for.</param>
        /// <returns>A list of InstallerDetail objects representing installation details.</returns>
        private static List<InstallerDetail> GetInstallDetailListForScan(Product product)
        {
            List<InstallerDetail> result = new List<InstallerDetail>();
            bool installerStillExists = true;
            int  index = 0;

            while(installerStillExists)
            {
                try
                {

                    // Note a 2 is used for checking applicability for a signature
                    // This will get the currently installed product.
                    string installDetailString = OESISPipe.GetLatestInstallerScan(product.signatureId,index);

                    // Parse the installer detail string into InstallerDetail object.
                    InstallerDetail currentDetail = OESISUtil.GetInstallerDetail(installDetailString);
                    index++;

                    // Check if installer detail exists (-1039 indicates no more installers)
                    if (currentDetail.result_code != -1039)
                    {
                        result.Add(currentDetail);
                    }
                    else
                    {
                        break;
                    }
                }
                catch(Exception e)
                {
                    Logger.Log("Installer not available. " + e);
                    break;
                }
            }

            return result;
        }


        /// <summary>
        /// Orchestrates the scanning process for all products to detect vulnerabilities, patch levels, and installation details.
        /// </summary>
        /// <param name="scanWindows">Flag indicating whether to scan Windows products.</param>
        /// <returns>A dictionary where the key is the product signature ID and the value is a ProductScanResult object containing scan results.</returns>
        public static Dictionary<string, ProductScanResult> Scan(bool scanWindows)
        {
            Dictionary<string, ProductScanResult> result = new Dictionary<string, ProductScanResult>();

            // 
            // Check to make sure that vmod.dat is available in the working directory
            //
            OESISUtil.ValidateDatabaseFiles();

            //
            // First initialize the OESIS Framework
            //
            OESISPipe.InitializeFramework(false);

            //
            // Now Load all the Patch databases
            //
            OESISPipe.LoadPatchDatabase(VAPMSettings.THIRD_PARTY_PATCH_DB, ""); // Note for a scan only you can skip loading this.  Checksums are not needed for scan
            OESISPipe.ConsumeOfflineVmodDatabase(VAPMSettings.THIRD_PARTY_VULNERABILITY_DB); // This loads Third-Party Patches. You can also use vmod-oft.dat if you do not need a CVE Description or text

            //
            // Load Windows Detection libraries
            //
            if (scanWindows)
            {
                OESISPipe.LoadPatchDatabase(VAPMSettings.WINDOWS_PATCH_DB, ""); // This is needed for scanning for CVE's in Microsoft Products. 
                OESISPipe.ConsumeOfflineVmodDatabase(VAPMSettings.WINDOWS_VULNERABILITY_DB); // This is needed for Microsoft Product CVE Detection
            }

            //
            // Detect all the installed Applications
            //
            string productsJson = OESISPipe.DetectProducts();
            List<Product> productList = OESISUtil.GetProductList(productsJson);




            Logger.Log("{0, 5} {1,-50} {2,-10}", "SigId", "Product", "CVE Count");
            Logger.Log("------------------------------------------------------------------------------------------------------------------------");


            //
            // Iterate through all the different products and check for vulnerabilities
            //
            // Every detected product is listed. The SDK cannot answer every question for every
            // product (no patch data, no CVE data, a version it cannot read), so each call is
            // tried on its own: a failed one leaves that part "Not assessed" instead of dropping
            // the product from the results.
            //
            foreach (Product current in productList)
            {
                ProductScanResult productScanResult = new ProductScanResult();
                productScanResult.product = current;
                productScanResult.cveDetailList = new List<CVEDetail>();
                productScanResult.installDetail = new List<InstallerDetail>();
                productScanResult.patchLevelDetail = new PatchLevelDetail { latestVersion = "", isLatest = true };
                productScanResult.cveJson = "";
                current.versionDetail = new VersionDetail { version = "", architecture = "", language = "" };

                if (string.IsNullOrEmpty(current.signatureId))
                {
                    // No signature: the per-product methods cannot be called for it.
                    productScanResult.patchLevelAssessed = false;
                    productScanResult.cvesAssessed = false;
                    Logger.Log("{0, 5} {1,-50} {2,-10}", "-", current.name, "Not assessed (" + current.dataSource + ", no signature)");
                }
                else
                {
                    try { current.versionDetail = GetVersion(current); }
                    catch (Exception e) { Logger.Log("Version not available for " + current.signatureId + " " + current.name + ": " + e.Message); }

                    try { productScanResult.patchLevelDetail = GetPatchLevel(current); }
                    catch (Exception e)
                    {
                        productScanResult.patchLevelAssessed = false;
                        Logger.Log("Patch level not assessed for " + current.signatureId + " " + current.name + ": " + e.Message);
                    }

                    try { productScanResult.cveDetailList = GetVulnerabilities(current, out productScanResult.cveJson); }
                    catch (Exception e)
                    {
                        productScanResult.cvesAssessed = false;
                        productScanResult.cveDetailList = new List<CVEDetail>();
                        Logger.Log("CVEs not assessed for " + current.signatureId + " " + current.name + ": " + e.Message);
                    }

                    try { productScanResult.installDetail = GetInstallDetailListForScan(current); }
                    catch (Exception e) { Logger.Log("Installer not available for " + current.signatureId + " " + current.name + ": " + e.Message); }
                }

                string key = string.IsNullOrEmpty(current.signatureId) ? current.dataSource + ":" + current.name : current.signatureId;
                for (int copy = 2; result.ContainsKey(key); copy++)
                {
                    key = (string.IsNullOrEmpty(current.signatureId) ? current.dataSource + ":" + current.name : current.signatureId) + "#" + copy;
                }
                productScanResult.key = key;
                result.Add(key, productScanResult);
            }

            OESISPipe.Teardown();

            return result;
        }

    }
}
