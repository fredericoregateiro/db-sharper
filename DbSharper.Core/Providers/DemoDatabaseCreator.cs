using Microsoft.Data.Sqlite;

namespace DbSharper.Core.Providers;

public static class DemoDatabaseCreator
{
    public static void CreateSampleDatabase(string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        if (File.Exists(filePath))
            File.Delete(filePath);

        using (var conn = new SqliteConnection($"Data Source={filePath};Pooling=False"))
        {
            conn.Open();

        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;

        cmd.CommandText = """
            PRAGMA foreign_keys = ON;

            CREATE TABLE categories (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE,
                description TEXT
            );

            CREATE TABLE customers (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                full_name TEXT NOT NULL,
                email TEXT NOT NULL UNIQUE,
                country TEXT NOT NULL,
                tier TEXT NOT NULL DEFAULT 'standard',
                created_at TEXT NOT NULL
            );

            CREATE TABLE products (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                category_id INTEGER NOT NULL REFERENCES categories(id),
                sku TEXT NOT NULL UNIQUE,
                name TEXT NOT NULL,
                unit_price REAL NOT NULL,
                stock_qty INTEGER NOT NULL DEFAULT 0,
                is_active INTEGER NOT NULL DEFAULT 1
            );

            CREATE TABLE orders (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                customer_id INTEGER NOT NULL REFERENCES customers(id),
                status TEXT NOT NULL,
                total_amount REAL NOT NULL,
                ordered_at TEXT NOT NULL,
                notes TEXT
            );

            CREATE TABLE order_items (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                order_id INTEGER NOT NULL REFERENCES orders(id) ON DELETE CASCADE,
                product_id INTEGER NOT NULL REFERENCES products(id),
                quantity INTEGER NOT NULL,
                unit_price REAL NOT NULL
            );

            CREATE INDEX idx_orders_customer ON orders(customer_id);
            CREATE INDEX idx_orders_status ON orders(status);
            CREATE INDEX idx_products_category ON products(category_id);
            CREATE INDEX idx_order_items_order ON order_items(order_id);

            CREATE VIEW v_order_summary AS
            SELECT
                o.id AS order_id,
                c.full_name AS customer_name,
                c.country,
                o.status,
                o.total_amount,
                o.ordered_at
            FROM orders o
            JOIN customers c ON c.id = o.customer_id;
            """;
        cmd.ExecuteNonQuery();

        // Categories
        string[] cats = ["Databases", "Developer Tools", "Hardware", "Cloud Credits", "Books"];
        foreach (var cat in cats)
        {
            cmd.CommandText = "INSERT INTO categories (name, description) VALUES ($n, $d)";
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$n", cat);
            cmd.Parameters.AddWithValue("$d", $"{cat} catalog items");
            cmd.ExecuteNonQuery();
        }

        // Customers (60)
        string[] countries = ["PT", "US", "DE", "UK", "BR", "FR", "NL", "JP"];
        string[] tiers = ["free", "standard", "pro", "enterprise"];
        var rng = new Random(42);
        for (int i = 1; i <= 60; i++)
        {
            cmd.CommandText = """
                INSERT INTO customers (full_name, email, country, tier, created_at)
                VALUES ($fn, $em, $co, $ti, $ca)
                """;
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$fn", $"Customer {i:000}");
            cmd.Parameters.AddWithValue("$em", $"user{i}@example.dev");
            cmd.Parameters.AddWithValue("$co", countries[rng.Next(countries.Length)]);
            cmd.Parameters.AddWithValue("$ti", tiers[rng.Next(tiers.Length)]);
            cmd.Parameters.AddWithValue("$ca", DateTime.UtcNow.AddDays(-rng.Next(1, 400)).ToString("yyyy-MM-dd HH:mm:ss"));
            cmd.ExecuteNonQuery();
        }

        // Products (30)
        for (int i = 1; i <= 30; i++)
        {
            cmd.CommandText = """
                INSERT INTO products (category_id, sku, name, unit_price, stock_qty, is_active)
                VALUES ($cid, $sku, $nm, $pr, $sq, $act)
                """;
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$cid", ((i - 1) % cats.Length) + 1);
            cmd.Parameters.AddWithValue("$sku", $"SKU-{i:0000}");
            cmd.Parameters.AddWithValue("$nm", $"Dev Product #{i}");
            cmd.Parameters.AddWithValue("$pr", Math.Round(9.99 + rng.NextDouble() * 250.0, 2));
            cmd.Parameters.AddWithValue("$sq", rng.Next(0, 200));
            cmd.Parameters.AddWithValue("$act", i % 11 == 0 ? 0 : 1);
            cmd.ExecuteNonQuery();
        }

        // Orders (180) + Order Items (~360)
        string[] statuses = ["pending", "paid", "shipped", "delivered", "cancelled"];
        for (int i = 1; i <= 180; i++)
        {
            var custId = rng.Next(1, 61);
            var status = statuses[rng.Next(statuses.Length)];
            var orderedAt = DateTime.UtcNow.AddDays(-rng.Next(0, 180)).ToString("yyyy-MM-dd HH:mm:ss");
            var itemCount = rng.Next(1, 4);
            double total = 0;

            cmd.CommandText = """
                INSERT INTO orders (customer_id, status, total_amount, ordered_at, notes)
                VALUES ($cid, $st, 0, $oa, $nt);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$cid", custId);
            cmd.Parameters.AddWithValue("$st", status);
            cmd.Parameters.AddWithValue("$oa", orderedAt);
            cmd.Parameters.AddWithValue("$nt", i % 4 == 0 ? (object)DBNull.Value : $"Priority note #{i}");
            var orderId = Convert.ToInt64(cmd.ExecuteScalar());

            for (int j = 0; j < itemCount; j++)
            {
                var prodId = rng.Next(1, 31);
                var qty = rng.Next(1, 5);
                var price = Math.Round(15 + rng.NextDouble() * 120, 2);
                total += qty * price;

                cmd.CommandText = """
                    INSERT INTO order_items (order_id, product_id, quantity, unit_price)
                    VALUES ($oid, $pid, $qty, $pr)
                    """;
                cmd.Parameters.Clear();
                cmd.Parameters.AddWithValue("$oid", orderId);
                cmd.Parameters.AddWithValue("$pid", prodId);
                cmd.Parameters.AddWithValue("$qty", qty);
                cmd.Parameters.AddWithValue("$pr", price);
                cmd.ExecuteNonQuery();
            }

            cmd.CommandText = "UPDATE orders SET total_amount = $tot WHERE id = $oid";
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$tot", Math.Round(total, 2));
            cmd.Parameters.AddWithValue("$oid", orderId);
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
        }
    }
}
