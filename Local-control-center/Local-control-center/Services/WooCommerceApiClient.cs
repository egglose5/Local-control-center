using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace LaserControl.Services
{
    /// <summary>
    /// WooCommerce API client - fetches products only (no database writes).
    /// Credentials via parameters or environment variables (WC_CONSUMER_KEY / WC_CONSUMER_SECRET).
    /// </summary>
    public class WooCommerceApiClient
    {
        private readonly HttpClient _http;

        public WooCommerceApiClient(HttpClient httpClient)
        {
            _http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        }

        /// <summary>
        /// Get all products from WooCommerce
        /// </summary>
        /// <summary>
        /// Update a product in WooCommerce
        /// </summary>
        public async Task UpdateProductAsync(
            string apiBaseUrl,
            int productId,
            object updatePayload,
            string? consumerKey = null,
            string? consumerSecret = null)
        {
            if (string.IsNullOrWhiteSpace(apiBaseUrl))
                throw new ArgumentException("API base URL is required", nameof(apiBaseUrl));

            if (string.IsNullOrWhiteSpace(consumerKey))
                consumerKey = Environment.GetEnvironmentVariable("WC_CONSUMER_KEY");
            if (string.IsNullOrWhiteSpace(consumerSecret))
                consumerSecret = Environment.GetEnvironmentVariable("WC_CONSUMER_SECRET");

            if (string.IsNullOrWhiteSpace(consumerKey) || string.IsNullOrWhiteSpace(consumerSecret))
            {
                throw new InvalidOperationException("WooCommerce credentials not found.");
            }

            var url = BuildUrl(apiBaseUrl, consumerKey, consumerSecret, productId);
            var json = JsonSerializer.Serialize(updatePayload);
            using var content = new StringContent(json, Encoding.UTF8, "application/json");

            using var response = await _http.PutAsync(url, content);
            response.EnsureSuccessStatusCode();
        }

        public async Task<List<ProductDto>> GetAllProductsAsync(
            string apiBaseUrl,
            string? consumerKey = null,
            string? consumerSecret = null)
        {
            if (string.IsNullOrWhiteSpace(apiBaseUrl))
                throw new ArgumentException("API base URL is required", nameof(apiBaseUrl));

            // Use environment variables if not provided or configured as blank placeholders.
            if (string.IsNullOrWhiteSpace(consumerKey))
                consumerKey = Environment.GetEnvironmentVariable("WC_CONSUMER_KEY");
            if (string.IsNullOrWhiteSpace(consumerSecret))
                consumerSecret = Environment.GetEnvironmentVariable("WC_CONSUMER_SECRET");

            if (string.IsNullOrWhiteSpace(consumerKey) || string.IsNullOrWhiteSpace(consumerSecret))
            {
                throw new InvalidOperationException(
                    "WooCommerce credentials not found. " +
                    "Set WC_CONSUMER_KEY and WC_CONSUMER_SECRET environment variables " +
                    "or pass consumerKey/consumerSecret parameters.");
            }

            var products = new List<ProductDto>();
            const int perPage = 100;
            var page = 1;

            while (true)
            {
                var url = BuildUrl(apiBaseUrl, consumerKey, consumerSecret, perPage, page);
                var pageProducts = await FetchPageAsync(url);

                if (pageProducts.Count == 0) break;

                products.AddRange(pageProducts);
                page++;
            }

            return products;
        }

        private string BuildUrl(string apiBaseUrl, string key, string secret, int perPage, int page)
        {
            var url = new StringBuilder();
            url.Append(apiBaseUrl.TrimEnd('/'));
            url.Append($"/wp-json/wc/v3/products?per_page={perPage}&page={page}");
            url.Append($"&consumer_key={Uri.EscapeDataString(key)}&consumer_secret={Uri.EscapeDataString(secret)}");
            return url.ToString();
        }

        private string BuildUrl(string apiBaseUrl, string key, string secret, int productId)
        {
            var url = new StringBuilder();
            url.Append(apiBaseUrl.TrimEnd('/'));
            url.Append($"/wp-json/wc/v3/products/{productId}");
            url.Append($"?consumer_key={Uri.EscapeDataString(key)}&consumer_secret={Uri.EscapeDataString(secret)}");
            return url.ToString();
        }

        private async Task<List<ProductDto>> FetchPageAsync(string url)
        {
            using var response = await _http.GetAsync(url);
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadAsStringAsync();

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var products = new List<ProductDto>();
            if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in root.EnumerateArray())
                {
                    products.Add(MapToDto(item));
                }
            }
            return products;
        }

        private ProductDto MapToDto(JsonElement el)
        {
            return new ProductDto
            {
                Id = GetInt(el, "id") ?? 0,
                Name = GetString(el, "name"),
                Sku = GetString(el, "sku"),
                Price = GetDecimal(el, "price"),
                RegularPrice = GetDecimal(el, "regular_price"),
                SalePrice = GetDecimal(el, "sale_price"),
                StockQuantity = GetInt(el, "stock_quantity"),
                ManageStock = GetBool(el, "manage_stock"),
                Status = GetString(el, "status"),
                Description = GetString(el, "description"),
                ShortDescription = GetString(el, "short_description"),
                Categories = JsonSerializer.Serialize(el.GetPropertyOrNull("categories")),
                Images = JsonSerializer.Serialize(el.GetPropertyOrNull("images"))
            };
        }

        private static string? GetString(JsonElement el, string name)
        {
            if (!el.TryGetProperty(name, out var prop)) return null;
            if (prop.ValueKind == JsonValueKind.Null) return null;
            return prop.GetRawText().Trim('"');
        }

        private static int? GetInt(JsonElement el, string name)
        {
            if (!el.TryGetProperty(name, out var prop)) return null;
            return prop.ValueKind switch
            {
                JsonValueKind.Number when prop.TryGetInt32(out var i) => i,
                JsonValueKind.String when int.TryParse(prop.GetString(), out var i) => i,
                _ => null
            };
        }

        private static decimal? GetDecimal(JsonElement el, string name)
        {
            if (!el.TryGetProperty(name, out var prop)) return null;
            return prop.ValueKind switch
            {
                JsonValueKind.Number when prop.TryGetDecimal(out var d) => d,
                JsonValueKind.String when decimal.TryParse(prop.GetString(), out var d) => d,
                _ => null
            };
        }

        private static bool GetBool(JsonElement el, string name)
        {
            if (!el.TryGetProperty(name, out var prop)) return false;
            return prop.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Number => prop.TryGetInt32(out var i) && i != 0,
                JsonValueKind.String => bool.TryParse(prop.GetString(), out var b) && b,
                _ => false
            };
        }
    }

    public static class JsonElementExtensions
    {
        public static JsonElement? GetPropertyOrNull(this JsonElement el, string name)
        {
            return el.TryGetProperty(name, out var prop) && prop.ValueKind != JsonValueKind.Null
                ? prop
                : null;
        }
    }

    public class ProductDto
    {
        public int Id { get; set; }
        public string? Sku { get; set; }
        public string? Name { get; set; }
        public decimal? Price { get; set; }
        public decimal? RegularPrice { get; set; }
        public decimal? SalePrice { get; set; }
        public int? StockQuantity { get; set; }
        public bool ManageStock { get; set; }
        public string? Status { get; set; }
        public string? Description { get; set; }
        public string? ShortDescription { get; set; }
        public string? Categories { get; set; }
        public string? Images { get; set; }
    }
}