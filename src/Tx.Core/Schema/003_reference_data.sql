-- Initial reference data: five locations, 50 electronics products, and empty stock rows.
-- Reset keeps all of this (and restores the products' initial list cost and price).

insert into public.locations (id, code, name, city) values
 (1, 'DAL', 'Dallas',      'Dallas, TX'),
 (2, 'FTW', 'Fort Worth',  'Fort Worth, TX'),
 (3, 'HOU', 'Houston',     'Houston, TX'),
 (4, 'AUS', 'Austin',      'Austin, TX'),
 (5, 'SAT', 'San Antonio', 'San Antonio, TX');

insert into public.products (id, sku, name, description, typical_vendor, list_cost, list_price, initial_list_cost, initial_list_price)
select id, sku, name, description, typical_vendor, cost, price, cost, price from (values
 ( 1, 'SAM-TV55-4K',  'Samsung 55-in 4K Smart TV',        '55-inch 4K UHD LED smart TV with HDR and built-in streaming apps.',        'Samsung Electronics America', 329.00,  449.99),
 ( 2, 'SAM-TV65-QLED','Samsung 65-in QLED TV',            '65-inch QLED 4K TV with quantum-dot color and 120Hz refresh.',             'Samsung Electronics America', 699.00,  999.99),
 ( 3, 'SAM-TAB-A9',   'Samsung Galaxy Tab A9',            '8.7-inch Android tablet with 64GB storage and Wi-Fi.',                     'Samsung Electronics America', 109.00,  149.99),
 ( 4, 'SAM-SSD-1TB',  'Samsung 1TB Portable SSD',         'USB-C portable solid-state drive, up to 1,050 MB/s.',                      'Samsung Electronics America',  74.00,  109.99),
 ( 5, 'SAM-MON27C',   'Samsung 27-in Curved Monitor',     '27-inch 1080p curved monitor with 75Hz refresh.',                          'Samsung Electronics America', 109.00,  159.99),
 ( 6, 'SONY-NC-HP',   'Sony Noise-Canceling Headphones',  'Wireless over-ear headphones with noise canceling and 30-hour battery.',   'Sony Electronics',            239.00,  349.99),
 ( 7, 'SONY-EARBUD',  'Sony Wireless Earbuds',            'True wireless earbuds with charging case and water resistance.',           'Sony Electronics',             79.00,  119.99),
 ( 8, 'SONY-UBP4K',   'Sony 4K Blu-ray Player',           '4K Ultra HD Blu-ray player with HDR and Wi-Fi streaming.',                 'Sony Electronics',            179.00,  249.99),
 ( 9, 'SONY-PARTY',   'Sony Bluetooth Party Speaker',     'High-power Bluetooth party speaker with lights and 25-hour battery.',      'Sony Electronics',            249.00,  349.99),
 (10, 'SONY-CAMKIT',  'Sony Mirrorless Camera Kit',       '24MP mirrorless camera with 16-50mm lens.',                                'Sony Electronics',            699.00,  899.99),
 (11, 'APL-IPAD10',   'Apple iPad 10.9-in',               '10.9-inch iPad with 64GB storage and Wi-Fi.',                              'Apple Inc.',                  279.00,  349.00),
 (12, 'APL-APPRO',    'Apple AirPods Pro',                'Wireless earbuds with active noise cancellation and MagSafe case.',        'Apple Inc.',                  179.00,  249.00),
 (13, 'APL-WATCHSE',  'Apple Watch SE',                   'GPS smartwatch with 40mm aluminum case.',                                  'Apple Inc.',                  189.00,  249.00),
 (14, 'APL-MBA13',    'Apple MacBook Air 13-in',          '13-inch laptop with 8GB memory and 256GB SSD.',                            'Apple Inc.',                  849.00,  999.00),
 (15, 'APL-MAGKB',    'Apple Magic Keyboard',             'Wireless rechargeable keyboard for Mac and iPad.',                         'Apple Inc.',                   74.00,   99.00),
 (16, 'DELL-MON27',   'Dell 27-in Monitor',               '27-inch QHD IPS monitor with height-adjustable stand.',                    'Dell Technologies',           199.00,  279.99),
 (17, 'DELL-LAP15',   'Dell 15-in Laptop',                '15.6-inch laptop with Core i5, 16GB memory and 512GB SSD.',                'Dell Technologies',           529.00,  699.99),
 (18, 'DELL-DOCK',    'Dell Docking Station',             'USB-C dock with dual display output, Ethernet and 90W charging.',          'Dell Technologies',           159.00,  229.99),
 (19, 'DELL-KBM',     'Dell Wireless Keyboard and Mouse', 'Full-size wireless keyboard and mouse combo.',                             'Dell Technologies',            34.00,   49.99),
 (20, 'DELL-MON24',   'Dell 24-in Monitor',               '24-inch 1080p IPS monitor with thin bezels.',                              'Dell Technologies',            99.00,  149.99),
 (21, 'HP-LJPRO',     'HP LaserJet Pro Printer',          'Monochrome wireless laser printer, 40 pages per minute.',                  'HP Inc.',                     229.00,  329.99),
 (22, 'HP-ENVY-AIO',  'HP Envy All-in-One Printer',       'Color inkjet all-in-one: print, scan and copy, wireless.',                 'HP Inc.',                     119.00,  179.99),
 (23, 'HP-CB14',      'HP 14-in Chromebook',              '14-inch Chromebook with 4GB memory and 64GB storage.',                     'HP Inc.',                     189.00,  279.99),
 (24, 'HP-INK65-2PK', 'HP 65 Ink Cartridge 2-Pack',       'Black and tri-color ink cartridges.',                                      'HP Inc.',                      29.00,   44.99),
 (25, 'HP-USBC-DOCK', 'HP USB-C Dock',                    'USB-C dock with HDMI, DisplayPort and Ethernet.',                          'HP Inc.',                     129.00,  189.99),
 (26, 'LOGI-MOUSE',   'Logitech Wireless Mouse',          'Compact wireless mouse with USB receiver.',                                'Logitech',                     14.00,   24.99),
 (27, 'LOGI-WEBCAM',  'Logitech HD Webcam',               '1080p webcam with stereo microphones.',                                    'Logitech',                     49.00,   79.99),
 (28, 'LOGI-MECHKB',  'Logitech Mechanical Keyboard',     'Wireless mechanical keyboard with backlighting.',                          'Logitech',                     89.00,  129.99),
 (29, 'LOGI-HEADSET', 'Logitech Gaming Headset',          'Wired gaming headset with surround sound.',                                'Logitech',                     49.00,   79.99),
 (30, 'LOGI-REMOTE',  'Logitech Presentation Remote',     'Wireless presenter with laser pointer.',                                   'Logitech',                     29.00,   44.99),
 (31, 'ANK-65W',      'Anker 65W USB-C Charger',          'Compact 65W GaN charger with two USB-C ports.',                            'Anker Innovations',            29.00,   45.99),
 (32, 'ANK-PB20K',    'Anker 20000mAh Power Bank',        'High-capacity portable battery with USB-C fast charging.',                 'Anker Innovations',            32.00,   49.99),
 (33, 'ANK-HUB7',     'Anker 7-in-1 USB-C Hub',           'USB-C hub with HDMI, SD card reader and USB-A ports.',                     'Anker Innovations',            24.00,   39.99),
 (34, 'ANK-HDMI6',    'Anker 6-ft HDMI Cable',            'High-speed 4K HDMI cable, 6 feet.',                                        'Anker Innovations',             8.00,   14.99),
 (35, 'ANK-ROBOVAC',  'Anker Robot Vacuum',               'Self-charging robot vacuum with app control.',                             'Anker Innovations',           159.00,  229.99),
 (36, 'BOSE-BTSPK',   'Bose Bluetooth Speaker',           'Portable waterproof Bluetooth speaker.',                                   'Bose Corporation',             99.00,  149.00),
 (37, 'BOSE-QC',      'Bose QuietComfort Headphones',     'Wireless noise-canceling over-ear headphones.',                            'Bose Corporation',            249.00,  349.00),
 (38, 'BOSE-SNDBAR',  'Bose Smart Soundbar',              'Smart soundbar with voice assistant and Wi-Fi.',                           'Bose Corporation',            379.00,  499.00),
 (39, 'BOSE-SPORT',   'Bose Sport Earbuds',               'Wireless sport earbuds with secure fit.',                                  'Bose Corporation',            119.00,  179.00),
 (40, 'BOSE-HOMESPK', 'Bose Home Speaker',                'Smart home speaker with Wi-Fi and Bluetooth.',                             'Bose Corporation',            219.00,  299.00),
 (41, 'LEN-LAP15',    'Lenovo 15-in Laptop',              '15.6-inch laptop with Ryzen 5, 8GB memory and 512GB SSD.',                 'Lenovo',                      449.00,  599.99),
 (42, 'LEN-TAB11',    'Lenovo 11-in Tablet',              '11-inch Android tablet with 128GB storage.',                               'Lenovo',                      169.00,  229.99),
 (43, 'LEN-MON27',    'Lenovo 27-in Monitor',             '27-inch QHD monitor with USB-C.',                                          'Lenovo',                      219.00,  299.99),
 (44, 'LEN-MOUSE',    'Lenovo Wireless Mouse',            'Slim wireless mouse with Bluetooth.',                                      'Lenovo',                       15.00,   24.99),
 (45, 'LEN-PACK',     'Lenovo Laptop Backpack',           'Padded backpack for laptops up to 15.6 inches.',                           'Lenovo',                       29.00,   44.99),
 (46, 'LG-SB31',      'LG 3.1 Soundbar',                  '3.1-channel soundbar with wireless subwoofer.',                            'LG Electronics USA',          199.00,  279.99),
 (47, 'LG-OLED55',    'LG 55-in OLED TV',                 '55-inch 4K OLED smart TV.',                                                'LG Electronics USA',          999.00, 1299.99),
 (48, 'LG-UG27',      'LG 27-in UltraGear Monitor',       '27-inch QHD gaming monitor, 165Hz.',                                       'LG Electronics USA',          249.00,  349.99),
 (49, 'LG-BD-PORT',   'LG Portable Blu-ray Player',       'Portable Blu-ray player with 9-inch screen.',                              'LG Electronics USA',           99.00,  149.99),
 (50, 'LG-EARBUDS',   'LG Wireless Earbuds',              'Wireless earbuds with active noise cancellation.',                         'LG Electronics USA',           89.00,  129.99)
) as p(id, sku, name, description, typical_vendor, cost, price);

insert into public.stock_levels (location_id, product_id)
select l.id, p.id from public.locations l cross join public.products p;
